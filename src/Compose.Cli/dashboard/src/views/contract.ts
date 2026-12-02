////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/contract.ts
//
//  Abstract:
//      Contract page rendering and pattern interaction ownership.
//

import { el,replace,text } from "../ui/dom";
import { searchQuery,stableStringHash } from "../ui/format";
import { iconBadge } from "../ui/icons";
import { PageResource } from "../infrastructure/page_resource";
import { activePageSession,state } from "../state";
import { loadCachedContract } from "../infrastructure/cache";
import { transformIterationRunning } from "../infrastructure/lifecycle";
import type {
TransformContractResponse
} from "../types";
import {
copyValueButton,
openDashboardPathButton,
pathValueInput
} from "../ui/dashboard";
import { eventFilterChip } from "./event_presentation";
import { contractPatterns,isForbiddenPattern,renderPatternPreview } from "./evidence_projection";
import { updateContractLayout } from "./layout";
import { activePageData,bindControl,compactFilterDropdownConfig,countLabel,dashboardInfoDot,dashboardIterationInProgressAction,dashboardReviewChangesAction,dashboardSummaryPill,dashboardSummaryTextPill,div,empty,renderSelectDropdown,selectedWorkspaceDirectory,setHidden,showingCountLabel,syncDashboardCollapseButton } from "./view_shared";

/** Pattern role filters shown in the Contract control bar. */
const contractPatternRoleOptions = [
  ["all", "All patterns"],
  ["expected", "Expected"],
  ["forbidden", "Forbidden"],
];

/** Requests shell-owned contract editing from the Contract page. */
export const contractEditEventName = "compose-dashboard-edit-transform";
/** Requests shell-owned transform execution from the Contract page. */
export const contractRunEventName = "compose-dashboard-run-transform";

/** Rendering toggles for the compact scope group summary control. */
interface CompactScopeGroupOptions {
  /** Optional semantic color for the path chips. */
  tone?: "info" | "warning" | "error";
  /** Shared explanation shown on chip hover or focus. */
  chipTooltip?: string;
  showCount?: boolean;
  countValue?: number;
  countSingular?: string;
}
/** Creates the active Contract page resource. */
export function createContractPage(): PageResource<TransformContractResponse> {
  return new PageResource("transform", "contract", signal =>
    loadCachedContract(signal));
}
/** Renders contract in the active dashboard view. */
export function renderContract(detail: TransformContractResponse) {
  const hasContract = !!detail?.contract;
  setHidden("contract-message", hasContract && !detail?.error);
  setHidden("contract-body", !hasContract || !!detail?.error);
  if (detail?.error) {
    text("contract-message-title", "Contract could not be loaded");
    text("contract-message-detail", detail.error);
    return;
  }
  if (!detail?.contract) {
    text("contract-message-title", "No contract defined");
    text("contract-message-detail", "This transform does not have a saved contract yet.");
    return;
  }
  const contract = detail.contract;
  const patterns = contractPatterns(
    contract,
    detail.patternDefinitionAnalyses);
  const validations = contract.validationCommands ?? [];
  const requirements = contract.requirements ?? [];
  const sectionVisibility = contractOptionalSectionVisibility(contract);
  setHidden("contract-requirements-panel", !sectionVisibility.requirements);
  setHidden("contract-patterns-panel", !sectionVisibility.patterns);
  setHidden("contract-validation-panel", !sectionVisibility.validations);
  setHidden("contract-execution-panel", !sectionVisibility.execution);
  renderContractActions(detail);
  document.getElementById("contract-goal")?.classList.remove("subtle");
  text("contract-goal", contract.goal ?? "No goal captured.");
  replace("contract-validation-count", [
    dashboardSummaryPill(
      null,
      validations.length === 1 ? "validation" : "validations",
      validations.length,
      "neutral"),
  ]);
  text("contract-validation-label", "Validations");
  replace("contract-requirements-count", [
    dashboardSummaryPill(
      null,
      requirements.length === 1 ? "requirement" : "requirements",
      requirements.length,
      "neutral"),
  ]);
  text("contract-requirements-label", requirements.length === 1 ? "Requirement" : "Requirements");
  replace("contract-execution-capability-counts", [
    ...contractExecutionCapabilitySummaryPills(contract.execution),
  ]);
  renderScope(contract.scope ?? {}, detail.issueCaptures ?? [], contract.access);
  const visiblePatterns = filterContractPatterns(patterns);
  ensureSelectedPattern(visiblePatterns);
  const selectedIndex = Math.max(0, visiblePatterns.findIndex((pattern, index) =>
    patternKey(pattern, index) === state.selectedPatternId));
  const selectedPattern = visiblePatterns[selectedIndex] ?? visiblePatterns[0];
  const expectedPatternCount = patterns.filter((pattern) => !isForbiddenPattern(pattern)).length;
  const forbiddenPatternCount = patterns.length - expectedPatternCount;
  replace("contract-selected-pattern-index", expectedPatternCount
    ? [contractPatternFilterPill("expected", expectedPatternCount, "info")]
    : []);
  setHidden("contract-selected-pattern-index", expectedPatternCount === 0);
  replace("contract-forbidden-pattern-index", forbiddenPatternCount
    ? [contractPatternFilterPill("forbidden", forbiddenPatternCount, "warning")]
    : []);
  setHidden("contract-forbidden-pattern-index", forbiddenPatternCount === 0);
  renderContractPatternControls();
  const patternEmptyText = patterns.length ? "No patterns match the current filters." : null;
  replace("contract-patterns", renderRecipeList(visiblePatterns, patternEmptyText));
  text(
    "contract-pattern-list-foot",
    showingCountLabel(visiblePatterns.length, patterns.length, "pattern"));
  replace("contract-selected-pattern", selectedPattern
    ? [renderSelectedPattern(selectedPattern)]
    : [empty(patternEmptyText ?? "No pattern selected.")]);
  replace("contract-validations", renderValidationItems(validations, null));
  replace("contract-requirements", renderRequirementList(requirements, "No requirements defined."));
  replace("contract-execution-capabilities", renderContractExecutionCapabilities(
    contract.execution,
    detail.executionCapabilities,
    null));
  requestAnimationFrame(updateContractLayout);
}
/** Shows the running status or idle Review/Run and Edit actions. */
export function renderContractActions(detail: TransformContractResponse | null): void {
  const host = document.getElementById("contract-plan-status");
  if (!host || !detail?.contract) return;
  const status = state.statusResource?.data;
  const session = activePageSession();
  if (transformIterationRunning(status)) {
    host.hidden = false;
    host.replaceChildren(dashboardIterationInProgressAction());
    host.removeAttribute("title");
    return;
  }
  const disabledReason = !status ? "Waiting for the transform's status."
    : session.contractEditing ? "The transform editor is already open."
    : session.transformRunStarting ? "Run is already being configured or started." : null;
  const review = dashboardReviewChangesAction();
  const primary = review
    ?? dashboardSummaryTextPill("iteration", "run iteration", "info", disabledReason ?? "Run a new transform iteration", null,
        () => document.dispatchEvent(new Event(contractRunEventName)));
  primary.id = review ? "contract-review" : "contract-run";
  if (!review) {
    primary.setAttribute("aria-haspopup", "dialog");
    if (primary instanceof HTMLButtonElement) primary.disabled = disabledReason !== null;
  }
  const edit = dashboardSummaryTextPill("pencil", "edit", "neutral", disabledReason ?? "Edit the transform", null,
    () => document.dispatchEvent(new Event(contractEditEventName)));
  edit.id = "contract-edit";
  edit.setAttribute("aria-haspopup", "dialog");
  if (edit instanceof HTMLButtonElement) edit.disabled = disabledReason !== null;
  host.hidden = false;
  host.replaceChildren(primary, edit);
  host.removeAttribute("title");
}
/** Returns which optional Contract sections contain saved content. */
export function contractOptionalSectionVisibility(contract) {
  const execution = contract?.execution;
  return {
    requirements: Array.isArray(contract?.requirements) && contract.requirements.length > 0,
    patterns: (contractPatterns(contract).length > 0),
    validations: Array.isArray(contract?.validationCommands) && contract.validationCommands.length > 0,
    execution: (Array.isArray(execution?.skills) && execution.skills.length > 0)
      || (Array.isArray(execution?.subagents) && execution.subagents.length > 0)
      || (Array.isArray(execution?.mcpServers) && execution.mcpServers.length > 0),
  };
}
/** Renders execution capabilities authorized by the transform contract. */
export function renderContractExecutionCapabilities(execution, discovery, unavailableMessage = null) {
  if (unavailableMessage) return [empty(unavailableMessage)];
  const skills = contractExecutionEntries(execution?.skills, discovery?.skills);
  const subagents = contractExecutionEntries(execution?.subagents, discovery?.subagents);
  const mcpServers = contractExecutionEntries(execution?.mcpServers, discovery?.mcpServers);
  const capabilities = [];
  if (skills.length) capabilities.push(contractExecutionCapabilityGroup("Skills", skills));
  if (subagents.length) capabilities.push(contractExecutionCapabilityGroup("Subagents", subagents));
  if (mcpServers.length) capabilities.push(contractExecutionCapabilityGroup("MCP servers", mcpServers));
  return capabilities;
}
/** Returns one neutral count pill for each populated capability category. */
export function contractExecutionCapabilitySummaryPills(execution) {
  const categories = [
    ["skills", "skill", "skills"],
    ["subagents", "subagent", "subagents"],
    ["mcpServers", "MCP server", "MCP servers"],
  ];
  return categories.flatMap(([key, singular, plural]) => {
    const count = contractExecutionEntries(execution?.[key], []).length;
    return count
      ? [dashboardSummaryPill(null, count === 1 ? singular : plural, count, "neutral")]
      : [];
  });
}
/** Joins contract-authorized names with backend host discovery. */
export function contractExecutionEntries(values, discovered) {
  const discoverability = new Map((Array.isArray(discovered) ? discovered : [])
    .map(capability => [String(capability?.name ?? "").toLowerCase(), capability?.discoverable]));
  return (Array.isArray(values) ? values : [])
    .map(value => String(value ?? "").trim())
    .filter(Boolean)
    .map(name => ({
      name,
      discoverable: discoverability.get(name.toLowerCase()),
    }));
}
/** Renders one authorized execution capability group. */
function contractExecutionCapabilityGroup(label, capabilities) {
  const group = el("section", "contract-execution-capability-group");
  const values = el("div", "scope-chips contract-execution-capability-values");
  values.append(...capabilities.map(capability => contractExecutionCapabilityChip(capability)));
  group.append(el("h3", "", label), values);
  return group;
}
/** Renders one authorized capability, warning only when host discovery definitively missed it. */
function contractExecutionCapabilityChip(capability) {
  const unavailable = capability.discoverable === false;
  const chip = el(
    "code",
    `scope-chip contract-execution-capability-chip${unavailable ? " unavailable" : ""}`,
    capability.name);
  if (unavailable) {
    const message = "Authorized by this contract, but not currently available to the Copilot host. The capability may be missing, its directory, plugin, or MCP configuration may not be available, or its registered name may not match.";
    chip.dataset.tooltip = message;
    chip.setAttribute("aria-label", `${capability.name}. ${message}`);
    chip.setAttribute("tabindex", "0");
  }
  return chip;
}
/** Renders scope in the active dashboard view. */
export function renderScope(scope, issueCaptures = [], access = null) {
  const groups = [workspaceScopeGroup(selectedWorkspaceDirectory())];
  const issueImports = scope.issues?.imports ?? [];
  if (issueImports.length) {
    const capturesByIssueImportId = new Map(issueCaptures.map(capture => [String(capture?.issueImportId ?? ""), capture]));
    groups.push(issueImportScopeGroup(issueImports, capturesByIssueImportId));
  }
  if (scope.include?.length) {
    groups.push(
      compactScopeGroup(
        "Allowed paths",
        scope.include,
        "",
        "allowed file path",
        "",
        "allowed-scope-section",
        { showCount: false, chipTooltip: "Files matching this glob may be edited" },
      ),
    );
  }
  if (scope.exclude?.length) {
    groups.push(
      compactScopeGroup(
        "Excluded paths",
        scope.exclude,
        "",
        "excluded file path",
        "",
        "excluded-scope-section",
        { showCount: false, chipTooltip: "Files matching this glob cannot be edited" },
      ),
    );
  }
  if (access?.deny?.length) {
    groups.push(compactScopeGroup(
      "Denied paths", access.deny, "", "denied file path",
      "", "denied-scope-section",
      { showCount: false, tone: "error", chipTooltip: "Files matching this glob cannot be read or edited" }));
  }
  const externalReads = access?.allowExternalReads !== false;
  const advanced = [{
    label: externalReads ? "External reads allowed" : "External reads disabled",
    tooltip: externalReads ? "Allows reading files from outside the workspace"
      : "Restricts reads to the workspace and approved session context",
  }];
  if (scope.includeNestedRepos) advanced.push({
    label: "Nested repositories included",
    tooltip: "Includes nested Git repositories and submodules in the file scope",
  });
  if (scope.includeTemp) advanced.push({
    label: "Temporary files included",
    tooltip: "Includes files in the OS temporary directory in the file scope",
  });
  groups.push(scopeDetails(advanced));
  replace("contract-scope", groups);
}
/** Builds the workspace path shown first in contract scope. */
export function workspaceScopeGroup(workspacePath) {
  const group = el("section", "scope-section workspace-scope-section");
  const head = el("div", "scope-section-head");
  head.append(el("h3", "", "Workspace"));
  const row = el("span", "dashboard-value-row workspace-path-row");
  if (workspacePath) {
    row.append(
      pathValueInput(workspacePath, "dashboard-value workspace-path-value"),
      copyValueButton(workspacePath, "workspace path", "inline-copy-button dashboard-value-copy"),
      openDashboardPathButton("workspace", "workspace path"),
    );
  } else {
    row.append(el("span", "subtle", "Workspace path unavailable."));
  }
  group.append(head, row);
  return group;
}
/** Returns scope details for the active Contract view. */
export function scopeDetails(items: { label: string; tooltip: string }[]) {
  const group = el("section", "scope-section options-scope-section");
  const head = el("div", "scope-section-head");
  head.append(el("h3", "", "Options"));
  const chips = el("div", "scope-chips");
  for (const item of items) chips.append(scopeChip(item.label, item.tooltip));
  group.append(head, chips);
  return group;
}
/** Ensures selected pattern for the active page. */
export function ensureSelectedPattern(patterns) {
  if (!patterns.length) {
    state.selectedPatternId = null;
    activePageSession().expandedPatternIds.clear();
    return;
  }
  const visibleKeys = new Set(patterns.map((pattern, index) => patternKey(pattern, index)));
  for (const key of activePageSession().expandedPatternIds) {
    if (!visibleKeys.has(key)) activePageSession().expandedPatternIds.delete(key);
  }
  if (patterns.some((pattern, index) => patternKey(pattern, index) === state.selectedPatternId)) return;
  state.selectedPatternId = patternKey(patterns[0], 0);
}
/** Returns patterns matching the current text and role filters. */
export function filterContractPatterns(patterns) {
  const query = searchQuery(state.contractPatternSearch);
  return patterns.filter(pattern => {
    const forbidden = isForbiddenPattern(pattern);
    if (state.contractPatternRoleFilter === "expected" && forbidden) return false;
    if (state.contractPatternRoleFilter === "forbidden" && !forbidden) return false;
    if (!query) return true;
    return [pattern?.id, pattern?.title, pattern?.description]
      .some(value => String(value ?? "").toLowerCase().includes(query));
  });
}
/** Builds one count pill that toggles the existing Contract role filter. */
function contractPatternFilterPill(role: string, count: number, tone: string): HTMLElement {
  const selected = state.contractPatternRoleFilter === role;
  const actionLabel = selected
    ? "Show all patterns"
    : `Show only ${role} patterns`;
  const pill = dashboardSummaryPill(
    null,
    role,
    count,
    tone,
    actionLabel,
    null,
    () => setContractPatternFilter("role", selected ? "all" : role),
    selected);
  pill.setAttribute("aria-label", actionLabel);
  return pill;
}
/** Renders search, role, and collapse controls for Contract patterns. */
export function renderContractPatternControls(): void {
  const search = document.getElementById("contract-pattern-search") as HTMLInputElement | null;
  if (search && search.value !== state.contractPatternSearch) {
    search.value = state.contractPatternSearch;
  }
  renderSelectDropdown(
    "contract-pattern-role-filter",
    "contract-pattern-role",
    contractPatternRoleOptions,
    state.contractPatternRoleFilter,
    compactFilterDropdownConfig(160));
  const collapse = document.getElementById(
    "contract-pattern-collapse-expanded") as HTMLButtonElement | null;
  if (collapse) {
    syncDashboardCollapseButton(
      collapse,
      activePageSession().expandedPatternIds.size,
      "patterns",
      "patterns");
  }
  renderContractPatternActiveFilters();
}
/** Renders active Contract pattern filters using the shared chip primitive. */
export function renderContractPatternActiveFilters(): void {
  const host = document.getElementById("contract-pattern-active-filters");
  if (!host) return;
  const chips = [];
  if (state.contractPatternRoleFilter !== "all") {
    const label = contractPatternRoleOptions
      .find(([value]) => value === state.contractPatternRoleFilter)?.[1]
      ?? state.contractPatternRoleFilter;
    chips.push(eventFilterChip(
      "Role",
      label,
      () => setContractPatternFilter("role", "all")));
  }
  if (state.contractPatternSearch) {
    chips.push(eventFilterChip(
      "Search",
      state.contractPatternSearch,
      () => setContractPatternFilter("search", "")));
  }
  host.hidden = chips.length === 0;
  host.replaceChildren(...chips);
}
/** Applies one Contract pattern filter and re-renders the active page. */
export function setContractPatternFilter(name: string, value: string): void {
  if (name === "role") state.contractPatternRoleFilter = value || "all";
  if (name === "search") state.contractPatternSearch = value;
  renderContract(activePageData<TransformContractResponse>());
}

/** Resets Contract pattern filters and expansion state. */
export function resetContractPatternsPanel(): void {
  state.contractPatternRoleFilter = "all";
  state.contractPatternSearch = "";
  state.selectedPatternId = null;
  activePageSession().expandedPatternIds.clear();
  renderContract(activePageData<TransformContractResponse>());
}
/** Renders recipe list in the active dashboard view. */
export function renderRecipeList(patterns, emptyText = null) {
  if (!patterns.length) return [empty(emptyText ?? "No patterns yet. Expected patterns use find/ensure forms; forbidden patterns describe anti-patterns that must not be introduced.")];
  return patterns.map((pattern, index) => renderRecipeItem(pattern, index));
}
/** Renders recipe item in the active dashboard view. */
export function renderRecipeItem(pattern, index) {
  const key = patternKey(pattern, index);
  const expanded = activePageSession().expandedPatternIds.has(key);
  const roleClass = patternRoleClass(pattern);
  const tone = roleClass === "forbidden-pattern" ? "warning" : "info";
  const patternId = String(pattern.id ?? `pattern-${index + 1}`);
  const patternTitle = String(pattern.title ?? patternId);
  const row = el(
    "article",
    `recipe-row dashboard-status-row dashboard-status-row-tone-${tone} ${roleClass}${expanded
      ? " expanded selected"
      : ""}`);
  const button = el("button", `recipe-item ${roleClass}${expanded ? " selected" : ""}`);
  button.type = "button";
  button.setAttribute("aria-expanded", String(expanded));
  button.setAttribute("aria-controls", `recipe-inline-detail-${index + 1}`);
  button.addEventListener("click", () => {
    state.selectedPatternId = key;
    if (activePageSession().expandedPatternIds.has(key)) activePageSession().expandedPatternIds.delete(key);
    else activePageSession().expandedPatternIds.add(key);
    renderContract(activePageData());
  });
  button.append(
    iconBadge("chevron-right", `recipe-toggle-icon${expanded ? " expanded" : ""}`),
    iconBadge(roleClass === "forbidden-pattern" ? "ban" : "arrows", "recipe-pattern-icon"),
    el("span", "recipe-title", patternTitle),
  );
  row.append(button);
  if (expanded) {
    const detail = el("div", "recipe-inline-detail");
    detail.id = `recipe-inline-detail-${index + 1}`;
    detail.append(renderSelectedPattern(pattern, false));
    row.append(detail);
  }
  return row;
}
/** Renders selected pattern in the active dashboard view. */
export function renderSelectedPattern(pattern, includeHeader = true) {
  const inspector = el("section", `pattern-inspector selected-pattern ${patternRoleClass(pattern)}`);
  const sections = [];
  if (includeHeader) {
    sections.push(div([
      el("h3", "", pattern.title ?? pattern.id ?? "Pattern"),
      el("p", "subtle", pattern.description ?? "No description captured."),
    ]));
  } else {
    sections.push(el("p", "subtle", pattern.description ?? "No description captured."));
  }
  sections.push(renderPatternPreview(pattern, "leaf"));
  inspector.append(...sections);
  return inspector;
}
/** Binds controls owned by the active Contract page. */
export function bindContractControls(): void {
  bindControl("contract-pattern-search", "input", event => {
    state.contractPatternSearch = String(
      (event.target as HTMLInputElement | null)?.value ?? "");
    renderContract(activePageData<TransformContractResponse>());
  });
  bindControl("contract-pattern-collapse-expanded", "click", () => {
    activePageSession().expandedPatternIds.clear();
    renderContract(activePageData<TransformContractResponse>());
  });
}
/** Returns pattern role class for the active Contract view. */
export function patternRoleClass(pattern) {
  return isForbiddenPattern(pattern) ? "forbidden-pattern" : "expected-pattern";
}
/** Returns pattern key for the active Contract view. */
export function patternKey(pattern, _index) {
  return pattern.id
    ?? `${pattern.title ?? "pattern"}-${stableStringHash(JSON.stringify(pattern))}`;
}
/** Renders validation items in the active dashboard view. */
export function renderValidationItems(validations, emptyText = null) {
  if (!validations.length) return [empty(emptyText ?? "No validation commands defined.")];
  return validations.map((validation, index) => {
    const title = validation.id ?? "validation";
    const detail = validation.description ?? validation.command ?? "";
    const item = el("article", "validation-item validation-command-item");
    item.append(renderContractListContent(`#${index + 1}`, title, detail, "subtle", "terminal"));
    return item;
  });
}
/** Renders issue import paths as one flat scope row. */
export function issueImportScopeGroup(issueImports, capturesByIssueImportId) {
  const group = el("section", "scope-section issue-import-scope-section");
  const head = el("div", "scope-section-head");
  head.append(el("h3", "", "Issue importer"));
  group.append(head);
  const paths = el("div", "issue-import-paths");
  for (const importConfig of issueImports) {
    const capture = capturesByIssueImportId?.get(String(importConfig?.id ?? ""));
    const importName = importConfig?.id ?? "issue-import";
    const issuePath = importConfig?.path ?? capture?.sourcePath;
    if (!issuePath) continue;
    const resolvedIssuePath = String(issuePath);
    const row = el("span", "dashboard-value-row issue-import-row");
    row.append(
      pathValueInput(resolvedIssuePath, "dashboard-value issue-import-value"),
      copyValueButton(resolvedIssuePath, "issue import path", "inline-copy-button dashboard-value-copy"),
      openDashboardPathButton("issue-import", "issue import path", importName),
    );
    paths.append(row);
  }
  if (!paths.childElementCount) {
    paths.append(el("span", "subtle", "Issue path unavailable."));
  }
  group.append(paths);
  return group;
}
/** Renders requirement list in the active dashboard view. */
export function renderRequirementList(items, emptyText) {
  if (!items.length) return emptyText ? [empty(emptyText)] : [];
  return items.map((item, index) => {
    const description = String(item?.description ?? item ?? "");
    const id = String(item?.id ?? `requirement-${index + 1}`);
    const row = el("article", "checklist-item contract-list-item requirement");
    row.append(renderContractListContent(`#${index + 1}`, id, description, "requirement-description", "shield-check"));
    return row;
  });
}
/** Renders contract list content in the active dashboard view. */
export function renderContractListContent(index, title, description, descriptionClass = "", iconName = "") {
  const content = el("div", `contract-row-content${iconName ? " with-icon" : ""}`);
  const head = el("div", `contract-row-head${iconName ? " with-icon" : ""}`);
  head.append(el("span", "contract-row-index", index));
  if (iconName) head.append(iconBadge(iconName, "contract-row-icon"));
  head.append(el("strong", "contract-row-id", title));
  content.append(head, el("span", `contract-row-description${descriptionClass ? ` ${descriptionClass}` : ""}`, description));
  return content;
}
/** Returns compact scope group for the active Contract view. */
export function compactScopeGroup(label, items, emptyText, countSingular = "item", tooltip = "", sectionClass = "", options: CompactScopeGroupOptions = {}) {
  const group = el("section", `scope-section${sectionClass ? ` ${sectionClass}` : ""}`);
  const head = el("div", "scope-section-head");
  const title = el("h3", "", label);
  if (tooltip) {
    title.append(dashboardInfoDot(label, tooltip));
  }
  head.append(title);
  if (options.showCount !== false) {
    const countValue = options.countValue ?? items.length;
    const count = el("span", "count-badge scope-count", String(countValue));
    count.setAttribute("aria-label", countLabel(countValue, options.countSingular ?? countSingular));
    head.append(count);
  }
  group.append(head);
  if (!items.length) {
    group.append(el("p", "subtle", emptyText));
    return group;
  }
  const chips = el("div", "scope-chips");
  for (const item of items) {
    chips.append(scopeChip(item, options.chipTooltip, options.tone));
  }

  group.append(chips);
  return group;
}

/** Creates a read-only Scope chip using the shared hover and focus tooltip. */
function scopeChip(label: string, tooltip?: string, tone?: "info" | "warning" | "error"): HTMLElement {
  const chip = el("code", `scope-chip${tone ? ` ${tone}` : ""}`, label);
  if (tooltip) {
    chip.dataset.dashboardControlTooltip = "";
    chip.dataset.tooltip = tooltip;
    chip.dataset.tooltipPlacement = "below";
    chip.tabIndex = 0;
  }
  return chip;
}
