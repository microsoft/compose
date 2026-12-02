////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      dashboard-tests.ts
//
//  Abstract:
//      TypeScript runner for dashboard behavior tests.
//

import { existsSync, readFileSync } from "node:fs";
import { dirname, isAbsolute, join, relative, resolve, sep } from "node:path";
import { runBoundedRequests } from "../../Compose.Cli/dashboard/src/infrastructure/bounded_requests";
import { BoundedViewportHydrator } from "../../Compose.Cli/dashboard/src/infrastructure/viewport_hydrator";
import {
  cachedTargetProgress,
  invalidateCurrentTransformResourceCache,
  loadCachedTargetProgress,
  rememberCurrentTransformResource,
  resetCurrentTransformResourceCache,
  WeightedLruCache,
} from "../../Compose.Cli/dashboard/src/infrastructure/cache";
import { fixedRowWindow } from "../../Compose.Cli/dashboard/src/infrastructure/virtualized_rows";
import { SupplementalResourceController } from "../../Compose.Cli/dashboard/src/infrastructure/supplemental_resource_controller";
import {
  browserActionHeader,
  DashboardApiError,
  deleteJson,
  getJson,
  postActionJson,
  putJson,
} from "../../Compose.Cli/dashboard/src/infrastructure/api";
import { updateDashboardUserPreferences } from "../../Compose.Cli/dashboard/src/infrastructure/preferences";
import { diffEvidenceLineChipGroups, diffEvidenceLocationAnchors } from "../../Compose.Cli/dashboard/src/diff_evidence";
import { evidenceLedgerSources } from "../../Compose.Cli/dashboard/src/state/evidence";
import { dashboardNavigationView, dashboardVisibleViews } from "../../Compose.Cli/dashboard/src/state/navigation";
import { eventInsightsPresentation } from "../../Compose.Cli/dashboard/src/event_insights";
import {
  evidenceIssueSummaryCounts,
  evidenceIssueSummaryDetail,
  evidenceLocationRelevantEditRegions,
  evidenceLocationsRelevantDiffRows,
  evidencePatternFileRows,
  evidencePatternItem,
  evidencePatternShapeCandidatePairs,
} from "../../Compose.Cli/dashboard/src/views/evidence_projection";
import {
  evidenceExpectedPatternLocationStatusOptions,
  evidenceForbiddenPatternLocationStatusOptions,
  evidenceIssueFileRows,
  evidenceIssueLedgerDescription,
  evidenceIssueLocationView,
  evidenceIssueLocationStatusOptions,
  evidenceIssueStatusCounts,
  evidenceIssueTone,
  evidencePatternLocationView,
  evidencePatternRowStatus,
} from "../../Compose.Cli/dashboard/src/views/evidence";
import {
  eventDisplayLabel,
  eventIcon,
  eventIconTone,
  eventKindFilterValue,
  eventRailTone,
  eventSeverityMatchesFilter,
  eventSeverityTone,
  queueWorkItemDetailValue,
} from "../../Compose.Cli/dashboard/src/events";
import { targetFilters } from "../../Compose.Cli/dashboard/src/constants";
import {
  abortDashboardWork,
  dashboardInvalidationPlan,
  pauseDashboardWork,
  shouldAcceptDashboardInvalidation,
  shouldRefreshCatalogOnVisibility,
} from "../../Compose.Cli/dashboard/src/infrastructure/lifecycle";
import {
  applyEventFilterValue,
  acceptedEventPageIndex,
  eventApiQuery,
  eventRouteStateFromParams,
  filterEventsForDisplay,
  selectDropdownLayout,
  type EventFilterState,
} from "../../Compose.Cli/dashboard/src/state/event";
import { statusPresentationTitle, statusPresentationTone } from "../../Compose.Cli/dashboard/src/ui/presentation";
import { formatDurationMs } from "../../Compose.Cli/dashboard/src/ui/format";
import { PageResource } from "../../Compose.Cli/dashboard/src/infrastructure/page_resource";
import { targetPathKey } from "../../Compose.Cli/dashboard/src/infrastructure/identities";
import { SequencedResource,StaleResourceResponseError } from "../../Compose.Cli/dashboard/src/infrastructure/sequenced_resource";
import { normalizeReviewPageIndex,reviewIndexProjection,type ReviewChangeGroup,type ReviewChangeHydration } from "../../Compose.Cli/dashboard/src/state/review";
import { diffRoute, progressRoute, parseDashboardHashRoute } from "../../Compose.Cli/dashboard/src/routes";
import { activePageSession, state } from "../../Compose.Cli/dashboard/src/state";
import {
  acceptedTargetPageIndex,
  applyTargetFilterValue,
  parseTargetPageSize,
  targetApiQuery,
  targetRouteStateFromParams,
  type TargetPageState,
} from "../../Compose.Cli/dashboard/src/state/target";
import { sortTransformContextOptions, transformContextTimestamp } from "../../Compose.Cli/dashboard/src/state/workspace";
import { createPageResource } from "../../Compose.Cli/dashboard/src/views";
import {
  collapseReviewLocationDiffs,
  compactReviewRepresentativeLocations,
  captureReviewNavigationSnapshot,
  createReviewPage,
  ensureReviewLocation,
  loadReviewChildPage,
  loadReviewNode,
  reviewChangeDiffStats,
  reviewLocationDetailSlot,
  reviewLocationDiffLineTotals,
  reviewLocationKey,
  reviewFilteredGroups,
  reviewObservationScrollTarget,
  reviewChildrenRoute,
  reviewNodeRoute,
  reviewPageRoute,
  renderReviewLocationDiffDetail,
  restoreReviewNavigationSnapshot,
  setReviewEntryExpansionState,
} from "../../Compose.Cli/dashboard/src/views/review";
import { renderDashboardLayeredRowPendingBody } from "../../Compose.Cli/dashboard/src/views/view_shared";
import {
  activateReviewFeedbackBadge,
  countExplicitReviewFeedback,
  reviewActionsUnavailableReason,
  reviewDecisionRoute,
  reviewDecisionsRoute,
  reviewMutationError,
  shouldRenderReviewDecisionError,
  shouldRenderReviewDecisionDetail,
  type ReviewFeedbackBadgeScope,
  type ReviewFeedbackRevealScope,
} from "../../Compose.Cli/dashboard/src/views/review_decisions";
import { reviewIterationActionPresentation } from "../../Compose.Cli/dashboard/src/views/review_iteration";
import { reviewRefineActionDisabledReason } from "../../Compose.Cli/dashboard/src/views/review_refine";
import {
  buildDiffTree,
  diffEvidenceContext,
  diffFileMatchesFilters,
  diffShapePresentation,
  diffTreeAncestorPaths,
  evidenceSelectedDiffFile,
  firstDiffTreeFile,
  mergeChangedFileDetail,
} from "../../Compose.Cli/dashboard/src/views/changes";
import {
  alignSideBySideDiffRows,
  diffCodeSegments,
  diffChangeFactsForLine,
  diffChangeFactTooltip,
  diffEvidenceMarkerTooltip,
  hasTwoSidedDiffChanges,
  parseUnifiedDiffPatch,
  visibleDiffWhitespace,
} from "../../Compose.Cli/dashboard/src/views/diff";
import { contractExecutionEntries,contractOptionalSectionVisibility,patternKey } from "../../Compose.Cli/dashboard/src/views/contract";
import { applyEvidenceRouteParams, evidenceChangedFileApiPath, evidenceChangedFileDetailSlot, evidenceEntryApiPath } from "../../Compose.Cli/dashboard/src/views/evidence";
import { assistantUsageMetricItems,assistantUsageTokenItems,ensureSelectedEvent,eventDetailStatus,eventPayloadJson,eventPrimaryText,renderEventDetail,semanticClassificationMetricItems,sessionUsageContextItems,sessionUsageTokenItems } from "../../Compose.Cli/dashboard/src/views/progress";
import { progressTargetBadges,progressWorkbenchHasContent } from "../../Compose.Cli/dashboard/src/views/progress_targets";
import { dashboardContextOptions, isUnavailableTransform } from "../../Compose.Cli/dashboard/src/shell_context";
import type { DashboardView, DiffFileSelection, LooseRecord, TransformChangeFact, TransformDashboardContent, TransformEvent, TransformEventInsights, TransformReviewLocation, TransformReviewNodeDetail, TransformReviewPageIndex, TransformReviewValidationFinding } from "../../Compose.Cli/dashboard/src/types";

/** Defines the test case input shape. */
interface DashboardTestInput {
  operation: string;
  /** Authored payload used to protect the scenario input namespace. */
  scenarioInputs?: unknown;
  /** Authored payload used to protect the consumed-input namespace. */
  consumedInputNames?: unknown;
  /** Authored payload used to protect the consumed-property namespace. */
  consumedPropertyNames?: unknown;
  mode?: string;
  filter?: unknown;
  event?: TransformEvent;
  events?: TransformEvent[];
  initial?: Partial<EventFilterState>;
  actions?: Array<{ name: string; value: unknown }>;
  params?: string;
  route?: string;
  routes?: Array<{ label: string; route: string }>;
  workspace?: string;
  transform?: string;
  selectedFile?: DiffFileSelection;
  snapshot?: LooseRecord;
  hostRect?: { left: number; width: number };
  bounds?: { left: number; right: number };
  measuredWidth?: number;
  options?: any;
  overrides?: Record<string, unknown>;
  line?: any;
  file?: any;
  /** Selected source location used by projection scenarios. */
  location?: any;
  issueRows?: any[];
  scopedFiles?: any[];
  items?: any[];
  transforms?: any[];
  insights?: TransformEventInsights;
}

/** Defines one named Markdown input supplied with a dashboard case. */
interface DashboardScenarioInput {
  /** Second-level Markdown heading. */
  name: string;
  /** Optional fenced-code language. */
  language: string;
  /** Authored fenced input body. */
  text: string;
}

/** Out-of-band authored-content tracking for one proxied dashboard scenario. */
interface DashboardScenarioTracking {
  /** Exact top-level scenario properties consumed by the case. */
  consumedPropertyNames: Set<string>;
  /** Exact named Markdown inputs consumed by the case. */
  consumedInputNames: Set<string>;
  /** Named Markdown inputs collocated with the case. */
  inputs: DashboardScenarioInput[];
}

/** Executes one typed dashboard scenario operation. */
type DashboardCaseHandler =
  (input: DashboardTestInput) => string | Promise<string>;

/** Reusable dashboard operations selected by authored Markdown metadata. */
const dashboardCaseHandlers = {
  "review-entry-expansion": runReviewEntryExpansionCase,
  "review-wire-normalization": runReviewWireNormalizationCase,
  "virtual-row-window": runVirtualRowWindowCase,
  "diff-line-pairing": runDiffLinePairingCase,
  "bounded-requests": runBoundedRequestsCase,
  "bounded-viewport-hydration": runBoundedViewportHydrationCase,
  "weighted-lru-cache": runWeightedLruCacheCase,
  "directional-viewport-hydration": runDirectionalViewportHydrationCase,
  "dashboard-preferences": runDashboardPreferencesCase,
  "dashboard-api": runDashboardApiCase,
  "transform-resource-cache": runTransformResourceCacheCase,
  "dashboard-state-projections": runDashboardStateProjectionsCase,
  "lazy-dashboard-sources": runLazyDashboardSourcesCase,
  "diff-evidence-line-chips": runDiffEvidenceLineChipsCase,
  "changes-pattern-index": runChangesPatternIndexCase,
  "lazy-diff-evidence-merge": runLazyDiffEvidenceMergeCase,
  "lazy-evidence-file-detail": runLazyEvidenceFileDetailCase,
  "contract-execution-discovery": runContractExecutionDiscoveryCase,
  "contract-section-visibility": runContractSectionVisibilityCase,
  "status-presentation": runStatusPresentationCase,
  "progress-target-badge": runProgressTargetBadgeCase,
  "target-filters": () =>
    targetFilters.map(([id, label]) => `${id}:${label}`).join("\n"),
  "target-issue-counts": runTargetIssueCountsCase,
  "review-edit-group-issues": runReviewEditGroupIssuesCase,
  "review-groups": runReviewGroupsCase,
  "review-presentation-groups": runReviewPresentationGroupsCase,
  "transform-context-options": runTransformContextOptionsCase,
  "catalog-compatibility-options": runCatalogCompatibilityOptionsCase,
} satisfies Record<string, DashboardCaseHandler>;

/** Tracks runner state without injecting properties into authored scenario objects. */
const dashboardScenarioTracking = new WeakMap<DashboardTestInput, DashboardScenarioTracking>();

/** Executes scheduled dashboard renders deterministically in the Node test process. */
globalThis.requestAnimationFrame = callback => {
  callback(0);
  return 1;
};
globalThis.cancelAnimationFrame = () => {};

/** Creates normalized target paging state for route test cases. */
function createTargetState(value: Partial<TargetPageState> = {}): TargetPageState {
  return {
    targetFilter: value.targetFilter ?? "all",
    targetSearch: value.targetSearch ?? "",
    targetPageSize: value.targetPageSize ?? 25,
    targetPageIndex: value.targetPageIndex ?? 1,
  };
}

/** Formats target paging state. */
function formatTargetState(targetState: TargetPageState): string {
  return [
    `targetStatus=${targetState.targetFilter}`,
    `targetShow=${targetState.targetPageSize}`,
    `targetPage=${targetState.targetPageIndex}`,
    `targetSearch=${targetState.targetSearch || "<empty>"}`,
  ].join(" ");
}

/** Defines the test case shape. */
interface DashboardTestCase {
  testName: string;
  input: DashboardTestInput;
  /** Named Markdown inputs collocated with the case. */
  inputs: DashboardScenarioInput[];
}

/** Defines the structured batch supplied by the native test runner. */
interface DashboardTestRequest {
  cases: DashboardTestCase[];
}

/** Structured result returned to the native Compose test runner. */
interface DashboardTestResult {
  testName: string;
  ok: boolean;
  /** Exact top-level scenario properties consumed by the case. */
  consumedPropertyNames: string[];
  /** Exact named Markdown inputs consumed by the case. */
  consumedInputNames: string[];
  output?: string;
  stdout?: string;
  error?: {
    name: string;
    message: string;
    stack?: string;
  };
}

/** Raw CLI arguments passed to this test runner process. */
const args = process.argv.slice(2);
/** Path to the structured request JSON file supplied via `--request=`. */
const requestPath = args.find(arg => arg.startsWith("--request="))?.slice("--request=".length);
/** Parent process id supplied via `--parent-pid=`, used to detect an orphaned runner. */
const expectedParentPid = Number(args.find(arg => arg.startsWith("--parent-pid="))?.slice("--parent-pid=".length));
/** Interval that exits this process if its expected parent process has gone away. */
const parentWatchdog = Number.isSafeInteger(expectedParentPid) && expectedParentPid > 0
  ? setInterval(() => {
      if (process.ppid === expectedParentPid) return;
      process.stderr.write(`Dashboard test parent process ${expectedParentPid} exited.\n`);
      process.exit(1);
    }, 250)
  : undefined;
parentWatchdog?.unref();
if (!requestPath) throw new Error("Dashboard tests require a structured --request JSON file.");
/** Structured request describing which dashboard test cases to run. */
const request = JSON.parse(readFileSync(requestPath, "utf8")) as DashboardTestRequest;
if (!request.cases.length) throw new Error("No dashboard test cases found.");
process.stdout.write(JSON.stringify(await renderResults(request.cases)));

/** Finds the repository root from a child path. */
function findRepositoryRoot(startPath: string): string {
  let current = startPath;
  while (true) {
    if (existsSync(join(current, "Compose.slnx"))) return current;
    const parent = dirname(current);
    if (parent === current) throw new Error("Could not find Compose repository root.");
    current = parent;
  }
}

/** Requires an authored identifier to be a safe leaf/module name. */
function requireSafeModuleName(value: unknown, label: string): string {
  if (typeof value !== "string"
    || value.length === 0
    || value === "."
    || value === ".."
    || isAbsolute(value)
    || value.includes("/")
    || value.includes("\\")
    || !/^[A-Za-z0-9_-]+$/.test(value)) {
    throw new Error(`Unsafe ${label} module name.`);
  }
  return value;
}

/** Reads a validated view module only when its resolved path remains under the views root. */
function readContainedViewModule(viewsRoot: string, moduleName: unknown, label: string): string {
  const safeName = requireSafeModuleName(moduleName, label);
  const modulePath = resolve(viewsRoot, `${safeName}.ts`);
  const containedPath = relative(viewsRoot, modulePath);
  if (!containedPath
    || isAbsolute(containedPath)
    || containedPath === ".."
    || containedPath.startsWith(`..${sep}`)) {
    throw new Error(`Unsafe ${label} module path.`);
  }
  return readFileSync(modulePath, "utf8");
}

/** Executes every case independently for native test materialization. */
async function renderResults(cases: DashboardTestCase[]): Promise<DashboardTestResult[]> {
  const results = [];
  for (const testCase of cases) results.push(await runStructuredCase(testCase));
  return results;
}

/** Captures one case's output, diagnostics, and exception independently. */
async function runStructuredCase(testCase: DashboardTestCase): Promise<DashboardTestResult> {
  const output: string[] = [];
  const authoredPropertyNames = new Set(Object.keys(testCase.input));
  const tracking: DashboardScenarioTracking = {
    consumedPropertyNames: new Set<string>(),
    consumedInputNames: new Set<string>(),
    inputs: testCase.inputs,
  };
  const scenarioInput = new Proxy(testCase.input, {
    get(target, property, receiver) {
      if (typeof property === "string" && authoredPropertyNames.has(property)) {
        tracking.consumedPropertyNames.add(property);
      }
      return Reflect.get(target, property, receiver);
    },
  });
  dashboardScenarioTracking.set(scenarioInput, tracking);
  const previousLog = console.log;
  const previousWarn = console.warn;
  const previousError = console.error;
  const capture = (...values: unknown[]) => output.push(values.map(value =>
    typeof value === "string" ? value : JSON.stringify(value)).join(" "));
  console.log = capture;
  console.warn = capture;
  console.error = capture;
  try {
    const resultOutput = (await runCase(scenarioInput)).trimEnd();
    return {
      testName: testCase.testName,
      ok: true,
      consumedPropertyNames: [...tracking.consumedPropertyNames].sort(),
      consumedInputNames: [...tracking.consumedInputNames].sort(),
      output: resultOutput,
      stdout: output.join("\n"),
    };
  }
  catch (error) {
    const exception = error instanceof Error ? error : new Error(String(error));
    return {
      testName: testCase.testName,
      ok: false,
      consumedPropertyNames: [...tracking.consumedPropertyNames].sort(),
      consumedInputNames: [...tracking.consumedInputNames].sort(),
      stdout: output.join("\n"),
      error: {
        name: exception.name,
        message: exception.message,
        stack: exception.stack,
      },
    };
  }
  finally {
    console.log = previousLog;
    console.warn = previousWarn;
    console.error = previousError;
  }
}

/** Gets out-of-band authored-content tracking for one proxied scenario. */
function requireScenarioTracking(input: DashboardTestInput): DashboardScenarioTracking {
  const tracking = dashboardScenarioTracking.get(input);
  if (!tracking) throw new Error("Dashboard scenario content tracking is unavailable.");
  return tracking;
}

/** Gets one required named Markdown input. */
function requireScenarioInput(input: DashboardTestInput, name: string): DashboardScenarioInput {
  const tracking = requireScenarioTracking(input);
  const authored = tracking.inputs.find(item =>
    item.name.localeCompare(name, undefined, { sensitivity: "accent" }) === 0);
  if (!authored) throw new Error(`Dashboard scenario requires ## ${name}.`);
  tracking.consumedInputNames.add(authored.name);
  return authored;
}

/** Parses one required named JSON input. */
function parseScenarioInput<T>(input: DashboardTestInput, name: string): T {
  const authored = requireScenarioInput(input, name);
  try {
    return JSON.parse(authored.text) as T;
  }
  catch (error) {
    throw new Error(`Dashboard scenario input ## ${authored.name} is invalid JSON.`, {
      cause: error,
    });
  }
}

/** Creates the minimal DOM surface required by dashboard presentation helpers. */
function createDashboardDocumentShim(): Document {
  /** Creates one lightweight element node for projection rendering. */
  const createNode = (tagName: string) => {
    const node: any = {
      tagName: tagName.toUpperCase(),
      className: "",
      textContent: "",
      attributes: {},
      children: [],
      dataset: {},
      style: {},
      append(...children: any[]) {
        node.children.push(...children.filter(Boolean));
      },
      addEventListener() {},
      removeEventListener() {},
      setAttribute(name: string, value: string) {
        node.attributes[name] = String(value);
      },
    };
    node.classList = {
      add: (...names: string[]) => {
        node.className = [...new Set([...node.className.split(/\s+/u), ...names].filter(Boolean))].join(" ");
      },
      remove: (...names: string[]) => {
        node.className = node.className
          .split(/\s+/u)
          .filter((name: string) => name && !names.includes(name))
          .join(" ");
      },
      toggle: (name: string, force?: boolean) => {
        const enabled = force ?? !node.className.split(/\s+/u).includes(name);
        if (enabled) node.classList.add(name);
        else node.classList.remove(name);
        return enabled;
      },
      contains: (name: string) => node.className.split(/\s+/u).includes(name),
    };
    Object.defineProperty(node, "childElementCount", {
      get: () => node.children.length,
    });
    return node;
  };
  return {
    createElement: createNode,
    createElementNS: (_namespace: string, tagName: string) => createNode(tagName),
    createTextNode: (text: string) => ({
      textContent: text,
      children: [],
    }),
  } as unknown as Document;
}

/** Formats a dashboard element tree without depending on a browser serializer. */
function formatDashboardElementTree(node: any): string {
  const classSuffix = node.className
    ? `.${String(node.className).trim().split(/\s+/u).join(".")}`
    : "";
  const textSuffix = node.textContent ? `=${node.textContent}` : "";
  const children = (node.children ?? [])
    .filter(child => child?.tagName !== "SVG")
    .map(formatDashboardElementTree);
  return `${String(node.tagName ?? "node").toLowerCase()}${classSuffix}${textSuffix}${children.length ? `>[${children.join(",")}]` : ""}`;
}

/** Finds every lightweight dashboard node carrying one class. */
function findDashboardElements(node: any, className: string): any[] {
  if (!node) return [];
  return [
    ...(node.classList?.contains(className) ? [node] : []),
    ...(node.children ?? []).flatMap(child =>
      findDashboardElements(child, className)),
  ];
}

/** Formats present label-value items for stable test output. */
function formatPresentItems(
  items: ReadonlyArray<readonly unknown[]>,
): string[] {
  return items
    .filter(item => item[1] != null)
    .map(item => `${item[0]}=${item[1]}`);
}

/** Runs one dashboard test case. */
async function runCase(input: DashboardTestInput): Promise<string> {
  if (input.operation === "scenario-access-tracking") {
    const tracking = requireScenarioTracking(input);
    const authored = parseScenarioInput<{ value: string }>(input, "tracking input");
    const mode = input.mode;
    const output = [
      `value=${mode}:${authored.value}`,
      `properties=${[...tracking.consumedPropertyNames].sort().join(",")}`,
      `inputs=${[...tracking.consumedInputNames].sort().join(",")}`,
    ];
    if (Object.prototype.hasOwnProperty.call(input, "scenarioInputs")) {
      output.push(
        `reservedBefore=${[...tracking.consumedPropertyNames].sort().join(",")}`,
        `reserved=${String(input.scenarioInputs)}|${String(input.consumedInputNames)}|${String(input.consumedPropertyNames)}`,
        `reservedAfter=${[...tracking.consumedPropertyNames].sort().join(",")}`);
    }
    return output.join("\n");
  }
  if (input.operation === "severity-filter") {
    return formatEvents((input.events ?? []).filter(event =>
      eventSeverityMatchesFilter(event.severity, input.filter)));
  }
  if (input.operation === "display-filter") {
    return formatEvents(filterEventsForDisplay(input.events ?? [], createFilters(input.initial)));
  }
  if (input.operation === "event-tone") {
    return formatEventTones(input.events ?? []);
  }
  if (input.operation === "event-detail-fact-order") {
    const previousDocument = globalThis.document;
    const previousHtmlButtonElement = globalThis.HTMLButtonElement;
    const previousNode = globalThis.Node;
    try {
      globalThis.document = createDashboardDocumentShim();
      (globalThis as any).HTMLButtonElement = class {};
      (globalThis as any).Node = class {};
      const detail = renderEventDetail((input.events ?? [])[0] ?? {}, "");
      return findDashboardElements(detail, "dashboard-fact")
        .map(fact => fact.children?.[0]?.textContent ?? "")
        .join(" > ");
    }
    finally {
      if (previousDocument) globalThis.document = previousDocument;
      else delete (globalThis as any).document;
      if (previousHtmlButtonElement) globalThis.HTMLButtonElement = previousHtmlButtonElement;
      else delete (globalThis as any).HTMLButtonElement;
      if (previousNode) (globalThis as any).Node = previousNode;
      else delete (globalThis as any).Node;
    }
  }
  if (input.operation === "queue-event-presentation") {
    return (input.events ?? [])
      .map(event => `${event.kind}: summary=${event.summary ?? null} item=${queueWorkItemDetailValue(event)}`)
      .join("\n");
  }
  if (input.operation === "event-insights") {
    return runEventInsightsCase(input);
  }
  if (input.operation === "event-json-payload") {
    return (input.events ?? []).map(event => eventPayloadJson(event)).join("\n---\n");
  }
  if (input.operation === "assistant-usage-metrics") {
    return [
      "# Token breakdown",
      ...formatPresentItems(assistantUsageTokenItems(input.snapshot ?? {})),
      "# Metrics",
      ...formatPresentItems(assistantUsageMetricItems(input.snapshot ?? {})),
    ].join("\n");
  }
  if (input.operation === "semantic-classification-metrics") {
    return [
      ...(input.event ? [
        `Primary=${eventPrimaryText(input.event)}`,
        `Status=${eventDetailStatus(input.event) ?? "none"}`,
      ] : []),
      ...formatPresentItems(semanticClassificationMetricItems(input.snapshot ?? {})),
    ].join("\n");
  }
  if (input.operation === "diff-shape-presentation") {
    const pairs = diffShapePresentation(input.file ?? {});
    const scopedRegions = evidenceLocationRelevantEditRegions(
      { file: input.file ?? {} },
      input.location ?? {});
    const scopedPairs = diffShapePresentation(input.file ?? {}, scopedRegions);
    return [
      ...pairs.map(pair =>
        `${pair.before?.language ?? "none"}>${pair.after?.language ?? "none"}:${pair.occurrenceCount}`),
      `scoped=${scopedPairs.map(pair =>
        `${pair.before?.language ?? "none"}>${pair.after?.language ?? "none"}:${pair.occurrenceCount}`).join(",")}`,
    ].join("\n");
  }
  if (input.operation === "change-fact-highlights") {
    return runChangeFactHighlightsCase(input);
  }
  if (input.operation === "change-fact-rendering") {
    return runChangeFactRenderingCase(input);
  }
  if (input.operation === "session-usage-metrics") {
    return [
      "# Context window",
      ...formatPresentItems(sessionUsageContextItems(input.snapshot ?? {})),
      "# Token breakdown",
      ...formatPresentItems(sessionUsageTokenItems(input.snapshot ?? {})),
    ].join("\n");
  }
  /** Projects exact fact intervals, tooltips, and lazy-detail merge behavior. */
  function runChangeFactHighlightsCase(input: DashboardTestInput): string {
    const facts = input.items ?? [];
    const rows = parseScenarioInput<any[]>(input, "diff rows");
    const projected = rows.flatMap(row =>
      diffChangeFactsForLine(row, facts).map(decoration => {
        const text = row.text.slice(decoration.start, decoration.end);
        return `${decoration.side}:${row.oldLine || row.newLine}:${decoration.start}-${decoration.end}:`
          + diffChangeFactTooltip(decoration.facts, text, decoration.side);
      }));
    const merged = mergeChangedFileDetail(
      input.file ?? {},
      input.options?.detail ?? {});
    const emptyScope = mergeChangedFileDetail(
      { ...(input.file ?? {}), correlatedChangeFacts: [] },
      input.options?.detail ?? {});
    return [
      ...projected,
      `mergedAll=${(merged?.changeFacts ?? []).map(fact => fact.factId).join(",")}`,
      `mergedCorrelated=${(merged?.correlatedChangeFacts ?? []).map(fact => fact.factId).join(",")}`,
      `emptyScope=${(emptyScope?.correlatedChangeFacts ?? []).length}`,
    ].join("\n");
  }
  /** Verifies semantic fact atoms remain whole without presentation-only text matching. */
  function runChangeFactRenderingCase(input: DashboardTestInput): string {
    const authored = parseScenarioInput<{
      lines: Array<{
        row: any;
        facts: any[];
      }>;
    }>(input, "fact rendering");
    return authored.lines.flatMap(item => {
      const decorations = diffChangeFactsForLine(item.row, item.facts);
      const projected = diffCodeSegments(
        item.row.text,
        decorations,
        item.row.kind,
        false);
      const factSegments = projected.filter(segment => segment.facts.length > 0);
      const fragments = new Map<string, number>();
      for (const segment of factSegments) {
        for (const fact of segment.facts) {
          fragments.set(fact.factId, (fragments.get(fact.factId) ?? 0) + 1);
        }
      }
      return [
        `${item.row.kind}:text=${projected.map(segment => segment.text).join("")}`,
        ...factSegments.map(segment =>
          `${item.row.kind}:${segment.facts.map(fact => fact.factId).join("+")}`
          + `=${segment.text}:changed=${segment.highlighted}`),
        `${item.row.kind}:fragments=${[...fragments.entries()]
          .map(([factId, count]) => `${factId}:${count}`)
          .join(",")}`,
      ];
    }).join("\n");
  }
  if (input.operation === "filter-state") {
    return runFilterStateCase(input);
  }
  if (input.operation === "route-state") {
    return formatRouteState(eventRouteStateFromParams(new URLSearchParams(input.params ?? "")));
  }
  if (input.operation === "evidence-ledger-sources") {
    return runEvidenceLedgerSourcesCase(input);
  }
  if (input.operation === "pattern-evidence-presentation") {
    return runPatternEvidencePresentationCase(input);
  }
  if (input.operation === "pattern-shape-candidate-pairs") {
    const pairs = evidencePatternShapeCandidatePairs(input.items ?? []);
    return [
      `pairs=${pairs.length}`,
      ...pairs.map(pair => pair.map(candidate =>
        `${candidate.instanceId}:${candidate.formRole}:${candidate.shapes?.shapes?.[0]?.key ?? "none"}`)
        .join(">")),
    ].join("\n");
  }
  if (input.operation === "issue-ambiguity-presentation") {
    const authored = parseScenarioInput<any>(input, "ambiguity presentation");
    const summary = evidenceIssueSummaryCounts(input.snapshot ?? {});
    const rows = evidenceIssueStatusCounts(authored.rows);
    const previousDocument = globalThis.document;
    let presentation = "<none>";
    try {
      globalThis.document = createDashboardDocumentShim();
      const description = evidenceIssueLedgerDescription(authored.description);
      const locationView = evidenceIssueLocationView({
        fileLabel: authored.fileLabel,
        locationDetails: new Map(
          authored.locations.map(location => [location.key, location])),
      }, "issue-view");
      const titles = findDashboardElements(locationView, "dashboard-leaf-strip-title");
      presentation = [
        `description=${formatDashboardElementTree(description)}`,
        `titles=${titles.map(title => formatDashboardElementTree(title)).join("|")}`,
      ].join(" ");
    }
    finally {
      if (previousDocument) globalThis.document = previousDocument;
      else delete (globalThis as any).document;
    }
    return [
      `summary=${summary.resolved}/${summary.total} ambiguous=${summary.ambiguous}`,
      `detail=${evidenceIssueSummaryDetail(summary)}`,
      `tone=${evidenceIssueTone(authored.toneStatus)}`,
      `rows=${rows.resolved}/${rows.total} ambiguous=${rows.ambiguous}`,
      `filter=${evidenceIssueLocationStatusOptions.some(([value]) => value === authored.filterStatus)}`,
      `presentation=${presentation}`,
    ].join("\n");
  }
  if (input.operation === "issue-fact-scope") {
    const previousNode = globalThis.Node;
    try {
      (globalThis as any).Node = class {};
      const row = evidenceIssueFileRows(
        input.issueRows ?? [],
        {},
        input.scopedFiles ?? [])[0];
      return [
        `rows=${row ? 1 : 0}`,
        `locations=${row?.locationDetails?.size ?? 0}`,
        `facts=${(row?.file?.correlatedChangeFacts ?? []).map(fact => fact.factId).join(",") || "<none>"}`,
        `patch=${Boolean(row?.file?.rawPatch)}`,
      ].join("\n");
    }
    finally {
      if (previousNode) (globalThis as any).Node = previousNode;
      else delete (globalThis as any).Node;
    }
  }
  if (input.operation === "event-api-query") {
    return eventApiQuery(createFilters(input.initial), input.options ?? {});
  }
  if (input.operation === "dropdown-layout") {
    return formatDropdownLayout(selectDropdownLayout(
      input.hostRect ?? { left: 0, width: 0 },
      input.bounds ?? { left: 0, right: 0 },
      Number(input.measuredWidth) || 0));
  }
  if (input.operation === "duration-format") {
    return (input.items ?? [])
      .map(value => `${value}=${formatDurationMs(value)}`)
      .join("\n");
  }
  if (input.operation === "route-roundtrip") {
    return runRouteRoundtripCase(input);
  }
  if (input.operation === "events-route") {
    return runEventsRouteCase(input);
  }
  if (input.operation === "diff-route") {
    return runDiffRouteCase(input);
  }
  if (input.operation === "dashboard-bundle-symbols") {
    return runDashboardBundleSymbolsCase(input);
  }
  if (input.operation === "page-resource-lifecycle") {
    return runPageResourceLifecycleCase(input);
  }
  if (input.operation === "sequenced-resource-lifecycle") {
    return runSequencedResourceLifecycleCase(input);
  }
  if (input.operation === "supplemental-resource-lifecycle") {
    return runSupplementalResourceLifecycleCase(input);
  }
  if (input.operation === "page-resource-routes") {
    return runPageResourceRoutesCase(input);
  }
  if (input.operation === "dashboard-lifecycle") {
    return runDashboardLifecycleCase(input);
  }
  if (input.operation === "content-navigation") {
    return runContentNavigationCase(input);
  }
  if (input.operation === "review-detail-routes") {
    return runReviewDetailRoutesCase(input);
  }
  if (input.operation === "review-detail-requests") {
    return runReviewDetailRequestsCase(input);
  }
  if (input.operation === "review-diff-detail-structure") {
    const previousDocument = globalThis.document;
    const previousHtmlButtonElement = globalThis.HTMLButtonElement;
    const previousResizeObserver = globalThis.ResizeObserver;
    const previousAnimationFrame = globalThis.requestAnimationFrame;
    const previousCancelAnimationFrame = globalThis.cancelAnimationFrame;
    const previousPage = state.activePage;
    const resource = createReviewPage();
    try {
      globalThis.document = createDashboardDocumentShim();
      (globalThis as any).HTMLButtonElement = class {};
      (globalThis as any).ResizeObserver = class {
        observe() {}
        disconnect() {}
      };
      globalThis.requestAnimationFrame = callback => {
        callback(0);
        return 0;
      };
      globalThis.cancelAnimationFrame = () => {};
      state.activePage = resource;
      const location = parseScenarioInput<TransformReviewLocation>(
        input,
        "review location");
      const key = reviewLocationKey("change", location);
      const locationDetail: TransformReviewNodeDetail = {
        operation: "review.node",
        transformId: "transform",
        transformName: "Transform",
        lastEventSequence: 1,
        reviewRevision: "revision",
        scopeKind: "location",
        scopeKey: location.key,
        location,
        diff: requireScenarioInput(input, "diff location").text,
        changeFacts: parseScenarioInput<TransformChangeFact[]>(
          input,
          "change facts"),
      };
      resource.details.set(reviewLocationDetailSlot(key), locationDetail);
      const detail = renderReviewLocationDiffDetail(
        location,
        key,
        "review-detail");
      const hunk = findDashboardElements(
        detail,
        "dashboard-leaf-diff")[0];
      return [
        `detailClass=${detail.className}`,
        `hunkClass=${hunk?.className ?? "none"}`,
        `wrapperVirtualized=${detail.classList.contains("dashboard-layered-row-detail")}`,
        `hunkVirtualized=${hunk?.classList.contains("dashboard-layered-row-detail") ?? false}`,
        `hunkGrid=${hunk?.classList.contains("diff-hunk") ?? false}`,
        `diffRows=${findDashboardElements(hunk, "diff-line").length}`,
        `plainHighlights=${findDashboardElements(hunk, "diff-change-highlight").length}`,
        `factOverlays=${findDashboardElements(hunk, "diff-change-fact").length}`,
      ].join("\n");
    }
    finally {
      resource.dispose();
      state.activePage = previousPage;
      if (previousDocument) globalThis.document = previousDocument;
      else delete (globalThis as any).document;
      if (previousHtmlButtonElement) {
        globalThis.HTMLButtonElement = previousHtmlButtonElement;
      }
      else {
        delete (globalThis as any).HTMLButtonElement;
      }
      if (previousResizeObserver) {
        globalThis.ResizeObserver = previousResizeObserver;
      }
      else {
        delete (globalThis as any).ResizeObserver;
      }
      if (previousAnimationFrame) {
        globalThis.requestAnimationFrame = previousAnimationFrame;
      }
      else {
        delete (globalThis as any).requestAnimationFrame;
      }
      if (previousCancelAnimationFrame) {
        globalThis.cancelAnimationFrame = previousCancelAnimationFrame;
      }
      else {
        delete (globalThis as any).cancelAnimationFrame;
      }
    }
  }
  if (input.operation === "layered-pending-structure") {
    const previousDocument = globalThis.document;
    try {
      globalThis.document = createDashboardDocumentShim();
      const pending = renderDashboardLayeredRowPendingBody("Loading details");
      return [
        `tree=${formatDashboardElementTree(pending)}`,
        `reviewClasses=${findDashboardElements(pending, "review-node").length}`,
        `pendingRows=${findDashboardElements(pending, "dashboard-layered-pending-row").length}`,
      ].join("\n");
    }
    finally {
      if (previousDocument) globalThis.document = previousDocument;
      else delete (globalThis as any).document;
    }
  }
  if (input.operation === "review-fix-behaviors") {
    return runReviewFixBehaviorsCase(input);
  }
  if (input.operation === "review-refinement") {
    const rows = parseScenarioInput<Array<{ label: string; ready: boolean; busy: boolean; feedback: boolean }>>(
      input, "refinement states");
    return rows.map(row => {
      const reason = reviewRefineActionDisabledReason(row.ready, row.busy, row.feedback);
      return `${row.label}: enabled=${reason === null}; tooltip=${reason ?? "Refine review groups and observations"}; fullStop=${reason?.endsWith(".") ?? false}`;
    }).join("\n");
  }
  /** Exercises exact request ownership, focused rendering, deep-link selection, clamping, and catalog retry behavior. */
  function runReviewFixBehaviorsCase(input: DashboardTestInput): string {
    const authored = parseScenarioInput<any>(input, "review controls");
    const previousSelection = state.selectedEventSequence;
    state.selectedEventSequence = authored.selectedSequence;
    ensureSelectedEvent([{ sequence: authored.availableSequence }]);
    const preservedSelection = state.selectedEventSequence;
    state.selectedEventSequence = previousSelection;
    const firstFile = targetPathKey(authored.targetId, authored.filePaths[0]);
    const secondFile = targetPathKey(authored.targetId, authored.filePaths[1]);
    const snapshot = input.snapshot as any;
    const factReferences = Object.values(snapshot?.changes ?? {})
      .flatMap((change: any) => change.issueKeys ?? []);
    const reviewFactsResolve = factReferences.every((key: string) => Boolean(snapshot?.issues?.[key]));
    const reviewFactsShared = factReferences.length > new Set(factReferences).size;
    let parentReveals = 0;
    let childReveals = 0;
    let renders = 0;
    const parentScope: ReviewFeedbackBadgeScope = {
      key: authored.parentScopeKey,
      reveal: () => parentReveals++,
      operations: {
        requestRender: () => renders++,
      },
    };
    const childScope: ReviewFeedbackRevealScope = {
      key: authored.childScopeKey,
      reveal: () => childReveals++,
    };
    activateReviewFeedbackBadge(parentScope, [parentScope, childScope, childScope]);
    const [blockedSubmit, emptySubmit, readySubmit] =
      authored.iterationPresentations.map(reviewIterationActionPresentation);
    const fallbackPattern = authored.fallbackPatterns[1];
    const stableFallbackPatternKey =
      patternKey(fallbackPattern, 1) === patternKey(fallbackPattern, 0);
    const previousTargetFilter = state.reviewTargetFilter;
    const previousReviewSearch = state.reviewSearch;
    state.reviewTargetFilter = authored.filteredTarget;
    state.reviewSearch = "";
    const filteredGroups = reviewFilteredGroups(
      authored.targetFilteredGroups as any);
    state.reviewTargetFilter = previousTargetFilter;
    state.reviewSearch = previousReviewSearch;
    const filteredChange = filteredGroups[0]?.changes[0];
    const concreteObservationTarget = { id: "change" };
    const groupObservationTarget = reviewObservationScrollTarget({
        querySelector: () => concreteObservationTarget,
      } as unknown as HTMLElement) as unknown as { id: string };
    const findingObservationTarget = {
      id: "finding",
      querySelector: () => null,
    } as unknown as HTMLElement;
    const multipleCompactExamples = compactReviewRepresentativeLocations(
      { locations: authored.compactLocations },
      true).length;
    const singleCompactExample = compactReviewRepresentativeLocations(
      { locations: authored.compactLocations },
      false).length;
    return [
      `changedFileExact=${firstFile !== secondFile}`,
      `deepLinkPreserved=${preservedSelection}`,
      `serverClampedPage=${acceptedEventPageIndex(authored.pageIndex, authored.pageCount)}`,
      `catalogRetry=${authored.visibility.map(shouldRefreshCatalogOnVisibility).join("/")}`,
      `reviewFactsResolve=${reviewFactsResolve}`,
      `reviewFactsShared=${reviewFactsShared}`,
      `reviewDecisionDetail=none:${shouldRenderReviewDecisionDetail()} approval:${shouldRenderReviewDecisionDetail(authored.decisionKinds[0])} rejection:${shouldRenderReviewDecisionDetail(authored.decisionKinds[1])}`,
      `reviewDecisionError=none:${shouldRenderReviewDecisionError(undefined, null, authored.changeKey)} row:${shouldRenderReviewDecisionError(authored.decisionError, null, authored.changeKey)} editor:${shouldRenderReviewDecisionError(authored.decisionError, authored.changeKey, authored.changeKey)}`,
      `reviewFeedbackCount=${countExplicitReviewFeedback(authored.feedback)}`,
      `reviewFeedbackActivate=parent:${parentReveals} child:${childReveals} renders:${renders}`,
      `reviewMutationErrors=${authored.mutationErrors.map((item, index) =>
        `${authored.mutationErrorLabels[index]}:${reviewMutationError(new DashboardApiError(item.status, item.code, item.message))}`).join("|")}`,
      `reviewActionsBlocked=${reviewActionsUnavailableReason(false)}`,
      `reviewSubmitBlocked=${blockedSubmit.canStart}:${blockedSubmit.title}`,
      `reviewSubmitEmpty=${emptySubmit.canStart}:${emptySubmit.title}`,
      `reviewSubmitReady=${readySubmit.canStart}:${readySubmit.title}`,
      `stableFallbackPatternKey=${stableFallbackPatternKey}`,
      `singletonTargetFilter=${filteredChange?.targetIds.join(",")}:${filteredChange?.locations.map(location => location.targetId).join(",")}`,
      `observationScroll=${groupObservationTarget.id}/${(reviewObservationScrollTarget(
        findingObservationTarget) as unknown as { id: string }).id}`,
      `compactExamples=${multipleCompactExamples}/${singleCompactExample}`,
    ].join("\n");
  }
  const handler = dashboardCaseHandlers[input.operation];
  if (handler) return await handler(input);
  throw new Error(`Unsupported dashboard test operation '${input.operation}'.`);
}

/** Renders the filter-independent Event Insights presentation model. */
function runEventInsightsCase(input: DashboardTestInput): string {
  const presentation = eventInsightsPresentation(input.insights ?? {});
  return [
    `Alerts=${presentation.alerts.map(alert => `${alert.tone}:${alert.label}`).join("|") || "none"}`,
    ...presentation.metrics.map(metric => `${metric.label}=${metric.value}${metric.detail ? ` (${metric.detail})` : ""}`),
    `Phases=${presentation.phases.map(phase => `${phase.label}:${phase.duration}:${phase.share.toFixed(1)}%`).join("|")}`,
    `ModelMeta=${presentation.modelMeta.map(item =>
      `${item.label}:${item.value}${item.suffix ? ` \u00b7 ${item.suffix}` : ""}`).join("|")}`,
    `Models=${presentation.models.map(model => `${model.model}:${model.reasoning ?? "unknown"}:${model.calls}:${model.duration}:${model.tokens}:${model.aiCredits}`).join("|") || "none"}`,
    `Activity=${presentation.activity.map(item =>
      `${item.label}:${item.value}${item.added || item.removed ? `:${item.added ?? "+0"}:${item.removed ?? "\u22120"}` : ""}`).join("|")}`,
    `TargetActivity=${presentation.targetActivity.map(item => `${item.label}:${item.value}`).join("|") || "none"}`,
  ].join("\n");
}

/** Reads backend-projected issue summaries rendered for each change. */
function runReviewEditGroupIssuesCase(input: DashboardTestInput): string {
  const projection = reviewIndexProjection(input.snapshot as any);
  const lines: string[] = [];
  const changes = projection.groups.flatMap(group => group.changes)
    .sort((left, right) => left.editGroupId.localeCompare(right.editGroupId));
  for (const change of changes) {
    lines.push(`# ${change.editGroupId}`);
    for (const issue of change.issues.sort((left, right) =>
      (left.code ?? left.issueId).localeCompare(right.code ?? right.issueId))) {
      lines.push(`  ${issue.issueId}:${issue.code ?? "none"}:${issue.status ?? "none"}:${issue.targetId ?? "none"}`);
    }
  }
  return lines.join("\n");
}

/** Selects backend-projected recursive groups, changes, and locations. */
function runReviewGroupsCase(input: DashboardTestInput): string {
  const projection = reviewIndexProjection(input.snapshot as any);
  const lines = [
    `status=${projection.status} reason=${projection.reason ?? "none"} groups=${projection.groups.length} changes=${projection.changeCount} edits=${projection.editCount} files=${projection.fileCount}`,
  ];
  const append = (group, indent = "") => {
    lines.push(`${indent}# ${group.groupId}:${group.label}:${group.editCount}`);
    for (const change of group.changes) {
      lines.push(`${indent}  ${change.label} edits=${change.locations.length} issues=${change.issues.length}`);
      for (const location of change.locations) {
        lines.push(`${indent}    ${location.file ?? "none"}:${location.line ?? 0}:${location.targetId ?? "none"}`);
      }
    }
    for (const child of group.childGroups) append(child, indent + "  ");
  }
  for (const group of projection.groups) append(group);
  return lines.join("\n");
}

/** Projects canonical recursive Review groups without display-only regrouping. */
function runReviewPresentationGroupsCase(input: DashboardTestInput): string {
  const projection = reviewIndexProjection(input.snapshot as any);
  const lines: string[] = [];
  const append = (group, indent = "") => {
    lines.push(
      `${indent}${group.groupId}|${group.kind ?? "none"}|${group.label}|${group.description ?? "none"}|`
      + `children=${group.childGroups.length}|changes=${group.changes.map(change => change.key).join(",")}|edits=${group.editCount}`);
    for (const change of group.changes) {
      lines.push(`${indent}  ${change.key}|unclassified=${change.isUnclassified}`);
    }
    for (const child of group.childGroups) append(child, indent + "  ");
  };
  for (const group of projection.groups) append(group);
  return lines.join("\n");
}

/** Verifies transform-owned timestamps and newest-first ordering within selector groups. */
function runTransformContextOptionsCase(input: DashboardTestInput): string {
  const transforms = input.transforms ?? [];
  const options = transforms.map(transform => ({
    value: transform.id,
    label: transform.name,
    group: transform.group,
    timestamp: transformContextTimestamp(transform),
  }));
  return [
    ...options.map(option => `${option.value}:timestamp=${String(option.timestamp ?? "none")}`),
    `order=${sortTransformContextOptions(options).map(option => option.value).join(">")}`,
  ].join("\n");
}

/** Verifies compatible and unavailable catalog rows remain recognizable and deletable in the selector. */
function runCatalogCompatibilityOptionsCase(input: DashboardTestInput): string {
  const options = dashboardContextOptions(
    [{ workspace: { workspaceId: input.workspace }, transforms: input.transforms ?? [] }],
    transform => Boolean(transform?.isIncompatible)
      || String(transform?.statusPresentation?.state ?? "").toLowerCase() === "incompatible");
  return options.map(option =>
    `${option.transformId}:group=${option.group}|disabled=${option.disabled}|incompatible=${option.incompatible}|unavailable=${option.unavailable}|blocked=${isUnavailableTransform(option) || option.incompatible}|status=${option.statusPresentation?.state}|tone=${statusPresentationTone(option.statusPresentation)}|diagnostic=${Boolean(option.unavailabilityReason ?? option.incompatibilityReason)}|deletable=${Boolean(option.workspaceId && option.transformId)}`)
    .join("\n");
}

/** Runs a target issue evidence counts test case. */
function runTargetIssueCountsCase(input: DashboardTestInput): string {
  const targets = (input.snapshot?.targets ?? []) as LooseRecord[];
  const lines = targets.map(target => {
    const resolved = Number(target.issueEvidenceResolvedCount ?? 0);
    const unresolved = Number(target.issueEvidenceUnresolvedCount ?? 0);
    const unverified = Number(target.issueEvidenceUnverifiedCount ?? 0);
    const total = Number(target.issueEvidenceCount ?? 0);
    return `${target.targetId ?? "<none>"}=${resolved}/${total} resolved=${resolved} unresolved=${unresolved} unverified=${unverified}`;
  });
  const evidence = input.snapshot?.evidence ?? {};
  lines.push(`all=${Number(evidence.issueEvidenceResolvedCount ?? 0)}/${Number(evidence.issueEvidenceCount ?? 0)} resolved=${Number(evidence.issueEvidenceResolvedCount ?? 0)} unresolved=${Number(evidence.issueEvidenceUnresolvedCount ?? 0)} unverified=${Number(evidence.issueEvidenceUnverifiedCount ?? 0)}`);
  return lines.join("\n");
}

/** Runs a filter-state test case. */
function runFilterStateCase(input: DashboardTestInput): string {
  let filters = createFilters(input.initial);
  const lines: string[] = [];
  for (const action of input.actions ?? []) {
    filters = applyEventFilterValue(filters, action.name, action.value);
    lines.push(`after ${action.name}=${action.value}: ${formatFilters(filters)}`);
  }
  return lines.join("\n");
}

/** Runs a route round-trip test case. */
function runRouteRoundtripCase(input: DashboardTestInput): string {
  if (input.routes?.length) {
    return input.routes
      .map(item => `# ${item.label}\n${renderRouteRoundtripCase(item.route)}`)
      .join("\n");
  }
  return renderRouteRoundtripCase(input.route ?? "");
}

/** Renders one dashboard route round trip. */
function renderRouteRoundtripCase(route: string): string {
  const parsed = parseDashboardHashRoute(route);
  const routeState = eventRouteStateFromParams(parsed.params);
  const targetState = targetRouteStateFromParams(parsed.params);
  const previousWorkspace = state.selectedWorkspaceId;
  const previousTransform = state.selectedTransformId;
  const previousFilters = createFilters(state);
  const previousSelectedEventSequence = state.selectedEventSequence;
  const previousScrollToEventSequence = state.scrollToEventSequence;
  const previousTargetState = createTargetState(state);
  try {
    state.selectedWorkspaceId = parsed.params.get("workspace");
    state.selectedTransformId = parsed.params.get("transform");
    Object.assign(state, routeState);
    Object.assign(state, targetState);
    return [
      `view=${parsed.view}`,
      formatRouteState(routeState),
      formatTargetState(targetState),
      `targetApi=${targetApiQuery(targetState)}`,
      `route=${progressRoute()}`,
    ].join("\n");
  }
  finally {
    state.selectedWorkspaceId = previousWorkspace;
    state.selectedTransformId = previousTransform;
    Object.assign(state, previousFilters);
    state.selectedEventSequence = previousSelectedEventSequence;
    state.scrollToEventSequence = previousScrollToEventSequence;
    Object.assign(state, previousTargetState);
  }
}

/** Creates event filters with dashboard defaults. */
function createFilters(initial: Partial<EventFilterState> | undefined): EventFilterState {
  return {
    eventTargetFilter: initial?.eventTargetFilter ?? "all",
    eventCategoryFilter: initial?.eventCategoryFilter ?? "all",
    eventSeverityFilter: initial?.eventSeverityFilter ?? "info+",
    eventKindFilter: initial?.eventKindFilter ?? "all",
    eventWindowLimit: initial?.eventWindowLimit ?? 250,
    eventPageIndex: initial?.eventPageIndex ?? 1,
    eventSearch: initial?.eventSearch ?? "",
    eventSequenceFilter: initial?.eventSequenceFilter ?? null,
  };
}

/** Runs a progress-route test case. */
function runEventsRouteCase(input: DashboardTestInput): string {
  const previousWorkspace = state.selectedWorkspaceId;
  const previousTransform = state.selectedTransformId;
  try {
    state.selectedWorkspaceId = String(input.workspace ?? "");
    state.selectedTransformId = String(input.transform ?? "");
    return progressRoute(input.overrides ?? {});
  }
  finally {
    state.selectedWorkspaceId = previousWorkspace;
    state.selectedTransformId = previousTransform;
  }
}

/** Runs a diff-route test case. */
function runDiffRouteCase(input: DashboardTestInput): string {
  const previousWorkspace = state.selectedWorkspaceId;
  const previousTransform = state.selectedTransformId;
  const previousTargetFilter = state.diffTargetFilter;
  const previousChangeFilter = state.diffChangeFilter;
  const previousSearch = state.diffSearch;
  const previousSelectedFile = state.diffSelectedFile;
  const initial = input.initial as LooseRecord | undefined;
  try {
    state.selectedWorkspaceId = String(input.workspace ?? "");
    state.selectedTransformId = String(input.transform ?? "");
    state.diffTargetFilter = String(initial?.diffTargetFilter ?? "all");
    state.diffChangeFilter = String(initial?.diffChangeFilter ?? "all");
    state.diffSearch = String(initial?.diffSearch ?? "");
    state.diffSelectedFile = input.selectedFile ?? null;
    return diffRoute(input.overrides ?? {});
  }
  finally {
    state.selectedWorkspaceId = previousWorkspace;
    state.selectedTransformId = previousTransform;
    state.diffTargetFilter = previousTargetFilter;
    state.diffChangeFilter = previousChangeFilter;
    state.diffSearch = previousSearch;
    state.diffSelectedFile = previousSelectedFile;
  }
}

/** Runs a dashboard bundle symbol test case. */
function runDashboardBundleSymbolsCase(input: DashboardTestInput): string {
  const root = findRepositoryRoot(process.cwd());
  const bundle = readFileSync(join(root, "src", "Compose.Cli", "dashboard", "app.js"), "utf8");
  const styles = readFileSync(join(root, "src", "Compose.Cli", "dashboard", "styles.css"), "utf8");
  const required = (input.options?.requiredSymbols ?? []) as string[];
  const forbidden = (input.options?.forbiddenSymbols ?? []) as string[];
  const requiredStyles = (input.options?.requiredStyles ?? []) as string[];
  const lines = [
    ...required.map(symbol => `required:${symbol}=${bundle.includes(symbol) ? "present" : "missing"}`),
    ...forbidden.map(symbol => `forbidden:${symbol}=${bundle.includes(symbol) ? "present" : "absent"}`),
    ...requiredStyles.map(symbol => `required-style:${symbol}=${styles.includes(symbol) ? "present" : "missing"}`),
  ];
  return lines.join("\n");
}

/** Exercises generic invalidation, stale rejection, failure retention, pause, and disposal. */
async function runSequencedResourceLifecycleCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    invalidations: number[];
    responses: Array<{ lastEventSequence: number; value: string }>;
    failure: string;
  }>(input, "resource script");
  type Response = { lastEventSequence: number; value: string };
  const requests: Array<{
    signal: AbortSignal;
    resolve: (value: Response) => void;
    reject: (error: unknown) => void;
  }> = [];
  const resource = new SequencedResource<Response>(signal =>
    new Promise<Response>((resolve, reject) => {
      requests.push({ signal, resolve, reject });
      signal.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError")), { once: true });
    }));
  resource.invalidate(authored.invalidations[0]);
  const stale = resource.load().then(
    () => "accepted",
    error => error instanceof StaleResourceResponseError ? "stale" : error.name);
  requests[0].resolve(authored.responses[0]);
  const staleResult = await stale;
  const stalePending = resource.needsRefresh;
  const staleRequired = resource.requiredSequence;
  const current = resource.load();
  requests[1].resolve(authored.responses[1]);
  await current;
  const currentValue = resource.data?.value;
  const currentPending = resource.needsRefresh;
  resource.invalidate(authored.invalidations[1]);
  const raced = resource.load().then(
    () => "accepted",
    error => error instanceof StaleResourceResponseError ? "stale" : error.name);
  resource.invalidate(authored.invalidations[2]);
  requests[2].resolve(authored.responses[2]);
  const racedResult = await raced;
  const racedValue = resource.data?.value;
  const racedRequired = resource.requiredSequence;
  const caughtUp = resource.load();
  requests[3].resolve(authored.responses[3]);
  await caughtUp;
  resource.invalidate(authored.invalidations[3]);
  const failed = resource.load().then(() => "accepted", error => error.name);
  requests[4].reject(new Error(authored.failure));
  const failedResult = await failed;
  const failedValue = resource.data?.value;
  const failedPending = resource.needsRefresh;
  const paused = resource.load().then(() => "accepted", error => error.name);
  resource.pause();
  const pausedResult = await paused;
  const pausedSignal = requests[5].signal.aborted;
  const pausedPending = resource.needsRefresh;
  const resumed = resource.load();
  requests[6].resolve(authored.responses[4]);
  await resumed;
  const resumedSequence = resource.lastEventSequence;
  let invalidSequenceRejected = false;
  try {
    resource.invalidate(Number.POSITIVE_INFINITY);
  }
  catch (error) {
    invalidSequenceRejected = error instanceof RangeError;
  }
  resource.dispose();
  const disposed = await resource.load().then(
    () => false,
    error => SequencedResource.isCancellation(error));
  return [
    `stale=${staleResult} pending=${stalePending} required=${staleRequired}`,
    `current=${currentValue} acceptedPending=${currentPending}`,
    `advancedDuringLoad=${racedResult} retained=${racedValue} required=${racedRequired}`,
    `failed=${failedResult} retained=${failedValue} pending=${failedPending}`,
    `paused=${pausedResult} signalAborted=${pausedSignal} pending=${pausedPending}`,
    `resumedSequence=${resumedSequence} invalidRejected=${invalidSequenceRejected} disposed=${disposed}`,
  ].join("\n");
}

/** Exercises sequence-zero retry, pause/resume, and canonical commit ownership. */
async function runSupplementalResourceLifecycleCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    ownerId: string;
    slot: string;
    name: string;
    failure: string;
    retryDelayMilliseconds: number;
    refreshSequences: number[];
    delays: number[];
  }>(input, "supplemental script");
  type Owner = { id: string };
  type Value = { lastEventSequence: number };
  const owner: Owner = { id: authored.ownerId };
  let currentOwner: Owner | null = owner;
  let attempts = 0;
  const committed: number[] = [];
  let renders = 0;
  let cleared = 0;
  let releases = 0;
  const controller = new SupplementalResourceController<Owner, Value>({
    name: authored.name,
    slot: authored.slot,
    currentOwner: () => currentOwner,
    load: async (_owner, minimumSequence) => {
      attempts++;
      if (attempts === 1) throw new Error(authored.failure);
      return { lastEventSequence: minimumSequence };
    },
    commit: (_owner, value) => committed.push(value.lastEventSequence),
    release: () => { releases++; },
    render: () => { renders++; },
    clearLoading: () => { cleared++; },
    isCancellation: () => false,
    retryDelayMilliseconds: authored.retryDelayMilliseconds,
  });
  controller.refresh(authored.refreshSequences[0]);
  await new Promise(resolve => setTimeout(resolve, authored.delays[0]));
  const zeroSequenceAttempts = attempts;
  controller.pause();
  controller.refresh(authored.refreshSequences[1]);
  const pausedAttempts = attempts;
  await new Promise(resolve => setTimeout(resolve, authored.delays[1]));
  controller.resume();
  await new Promise(resolve => setTimeout(resolve, authored.delays[2]));
  currentOwner = null;
  controller.reset();
  return [
    `zeroSequenceAttempts=${zeroSequenceAttempts} commits=${committed[0]} renders=${renders}`,
    `pausedRequests=${attempts - pausedAttempts - 1} resumed=${committed[1]} clears=${cleared} releases=${releases}`,
  ].join("\n");
}

/** Exercises retained page refresh, pause/resume, stale rejection, and disposal. */
async function runPageResourceLifecycleCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    page: string;
    route: string;
    responses: Array<{ lastEventSequence: number; value: string }>;
    failure: string;
  }>(input, "page resource script");
  type Response = { lastEventSequence: number; value: string };
  const requests: Array<{
    signal: AbortSignal;
    resolve: (value: Response) => void;
    reject: (error: unknown) => void;
  }> = [];
  const resource = new PageResource<Response, Response>(authored.page, authored.route, signal =>
    new Promise<Response>((resolve, reject) => {
      requests.push({ signal, resolve, reject });
      signal.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError")), { once: true });
    }));
  const first = resource.load().then(() => "accepted", error => error.name);
  const second = resource.load();
  requests[1].resolve(authored.responses[0]);
  const firstResult = await first;
  await second;
  const staleResult = await resource.loadDetail(
    "stale",
    async () => authored.responses[1])
    .then(() => "accepted", error => error instanceof StaleResourceResponseError ? "stale" : error.name);
  await resource.loadDetail("focused", async () => authored.responses[2]);
  let resolveSupersededDetail: (value: Response) => void;
  const supersededDetail = resource.loadDetail(
    "race",
    () => new Promise<Response>(resolve => resolveSupersededDetail = resolve))
    .then(() => "accepted", error => error instanceof StaleResourceResponseError ? "stale" : error.name);
  await resource.loadDetail("race", async () => authored.responses[3]);
  resolveSupersededDetail!(authored.responses[4]);
  const supersededDetailResult = await supersededDetail;
  const retainedDetail = resource.details.get("race")?.value;
  const acceptedPage = resource.data?.value;
  const acceptedSequence = resource.lastEventSequence;
  const refresh = resource.load();
  const pendingRefreshPage = resource.data?.value;
  const pendingRefreshDetail = resource.details.get("race")?.value;
  requests[2].resolve(authored.responses[5]);
  await refresh;
  const refreshedPage = resource.data?.value;
  const detailsAfterRefresh = resource.details.size;
  const failedRefresh = resource.load().then(() => "accepted", error => error.name);
  requests[3].reject(new Error(authored.failure));
  const failedRefreshResult = await failedRefresh;
  const retainedAfterFailure = resource.data?.value;
  await resource.loadDetail("retained", async () => authored.responses[6]);
  let pausedDetailAborted = false;
  const pausedRefresh = resource.load().then(() => "accepted", error => error.name);
  const pausedDetail = resource.loadDetail("paused", signal =>
    new Promise<Response>((_resolve, reject) => {
      signal.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError")), { once: true });
    }))
    .catch(error => {
      pausedDetailAborted = error.name === "AbortError";
    });
  resource.pause();
  await pausedDetail;
  const pausedRefreshResult = await pausedRefresh;
  const pausedData = resource.data?.value;
  const pausedRetainedDetail = resource.details.get("retained")?.value;
  const resumedRefresh = resource.load();
  requests[5].resolve(authored.responses[7]);
  await resumedRefresh;
  const resumedData = resource.data?.value;
  let detailAborted = false;
  const pendingDetail = resource.loadDetail("pending", signal =>
    new Promise<Response>((_resolve, reject) => {
      signal.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError")), { once: true });
    }))
    .catch(error => {
      detailAborted = error.name === "AbortError";
    });
  resource.dispose();
  await pendingDetail;
  return [
    `superseded=${firstResult} signalAborted=${requests[0].signal.aborted}`,
    `current=${acceptedPage} sequence=${acceptedSequence}`,
    `staleDetail=${staleResult}`,
    `supersededDetail=${supersededDetailResult} retained=${retainedDetail}`,
    `refreshPendingPage=${pendingRefreshPage} refreshPendingDetail=${pendingRefreshDetail}`,
    `refreshed=${refreshedPage} detailsAfterRefresh=${detailsAfterRefresh}`,
    `failedRefresh=${failedRefreshResult} retainedAfterFailure=${retainedAfterFailure}`,
    `pausedRefresh=${pausedRefreshResult} pausedData=${pausedData} retainedDetail=${pausedRetainedDetail} detailAborted=${pausedDetailAborted}`,
    `resumed=${resumedData}`,
    `disposedData=${resource.data === null} disposedDetails=${resource.details.size} detailAborted=${detailAborted}`,
  ].join("\n");
}

/** Verifies every hash page maps to its finalized lazy backend resource. */
function runPageResourceRoutesCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<{
    filters: Partial<EventFilterState>;
    views: DashboardView[];
  }>(input, "page routes");
  const filters = createFilters(authored.filters);
  const lines = authored.views
    .map(view => {
      const resource = createPageResource(view, filters);
      const value = `${view}=${resource.route}`;
      resource.dispose();
      return value;
    });
  return lines.join("\n");
}

/** Exercises shared navigation with unfiltered, retained resource data and page failures. */
function runContentNavigationCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<{
    steps: Array<{
      label: string;
      content?: TransformDashboardContent | null;
      requested: DashboardView;
      errors?: DashboardView[];
      loading?: DashboardView;
      transformSelected?: boolean;
    }>;
  }>(input, "navigation script");
  let content: TransformDashboardContent | null = null;
  const markup = readFileSync(
    join(findRepositoryRoot(process.cwd()), "src/Compose.Cli/dashboard/index.html"), "utf8");
  const buttons = [...markup.matchAll(/<button\b[^>]*data-view-link="([^"]+)"/g)];
  const lines = [`markup-order=${buttons.map(match => match[1]).join(",")}`];
  for (const step of authored.steps) {
    if (step.content !== undefined) content = step.content;
    const errors = new Map((step.errors ?? []).map(view => [view, "Page load failed"]));
    const visible = dashboardVisibleViews(content, errors, step.loading ?? null, step.transformSelected ?? true);
    lines.push(`${step.label}: visible=${visible.join(",")} selected=${dashboardNavigationView(step.requested, visible, content?.review === true)}`);
  }
  return lines.join("\n");
}

/** Exercises invalidation selection and destructive versus retained cancellation. */
async function runDashboardLifecycleCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    resources: string[];
    views: DashboardView[];
    eventResources: string[];
    statusResources: string[];
    catalogResources: string[];
    sequences: number[];
  }>(input, "invalidation script");
  const contractResources = authored.resources;
  const contractPlans = authored.views
    .map(view => {
      const route = view === "transform" ? "contract" : view === "progress" ? "events" : view;
      const plan = dashboardInvalidationPlan(contractResources, route, view);
      return `${view}:status=${plan.reloadStatus} page=${plan.reloadActivePage} targets=${plan.reloadProgressTargets} catalog=${plan.refreshCatalog}`;
    });
  const progressEvents = dashboardInvalidationPlan(authored.eventResources, "events", "progress");
  const progressStatus = dashboardInvalidationPlan(authored.statusResources, "events", "progress");
  const progressBoth = dashboardInvalidationPlan(
    [...authored.eventResources, ...authored.statusResources], "events", "progress");
  const statusPlan = dashboardInvalidationPlan(authored.statusResources, "review", "review");
  const catalogPlan = dashboardInvalidationPlan(authored.catalogResources, "review", "review");
  const catalogRequest = new AbortController();
  let statusLoadCount = 0;
  let statusSignal: AbortSignal | null = null;
  const status = new SequencedResource<{ lastEventSequence: number }>(signal => {
    statusSignal = signal;
    if (++statusLoadCount === 1) return Promise.resolve({ lastEventSequence: authored.sequences[0] });
    return new Promise((_resolve, reject) => {
      signal.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError")), { once: true });
    });
  });
  await status.load();
  status.invalidate(authored.sequences[1]);
  const pausedStatus = status.load().then(() => "accepted", error => error.name);
  const page = new PageResource<{ lastEventSequence: number }>(
    "review", "review", async () => ({ lastEventSequence: authored.sequences[0] }));
  await page.load();
  await page.loadDetail("focused", async () => ({ lastEventSequence: authored.sequences[0] }));
  pauseDashboardWork(catalogRequest, status, page);
  const pausedStatusResult = await pausedStatus;
  const pausedData = page.data?.lastEventSequence;
  const pausedDetails = page.details.size;
  const resumed = await page.load().then(value => value.lastEventSequence);
  const destructiveCatalogRequest = new AbortController();
  const destructiveStatus = new SequencedResource(async () => ({
    lastEventSequence: authored.sequences[0],
  }));
  await destructiveStatus.load();
  abortDashboardWork(destructiveCatalogRequest, destructiveStatus, page);
  const statusDisposed = destructiveStatus.load().then(
    () => false,
    error => SequencedResource.isCancellation(error));
  const disposed = page.load().then(() => false, error => PageResource.isCancellation(error));
  return [
    ...contractPlans,
    `progressEvents:status=${progressEvents.reloadStatus} page=${progressEvents.reloadActivePage} targets=${progressEvents.reloadProgressTargets}`,
    `progressStatus:status=${progressStatus.reloadStatus} page=${progressStatus.reloadActivePage} targets=${progressStatus.reloadProgressTargets}`,
    `progressBoth:status=${progressBoth.reloadStatus} page=${progressBoth.reloadActivePage} targets=${progressBoth.reloadProgressTargets}`,
    `statusOnly:status=${statusPlan.reloadStatus} page=${statusPlan.reloadActivePage} catalog=${statusPlan.refreshCatalog}`,
    `catalogOnly:status=${catalogPlan.reloadStatus} page=${catalogPlan.reloadActivePage} catalog=${catalogPlan.refreshCatalog}`,
    `invalidation:older=${shouldAcceptDashboardInvalidation(authored.sequences[2], authored.sequences[3])} same=${shouldAcceptDashboardInvalidation(authored.sequences[2], authored.sequences[2])} newer=${shouldAcceptDashboardInvalidation(authored.sequences[2], authored.sequences[4])}`,
    `hidden:catalogAborted=${catalogRequest.signal.aborted} status=${pausedStatusResult} statusAborted=${statusSignal?.aborted} statusPending=${status.needsRefresh} retainedData=${pausedData} retainedDetails=${pausedDetails} resumed=${resumed}`,
    `switched:catalogAborted=${destructiveCatalogRequest.signal.aborted} statusDisposed=${await statusDisposed} pageDisposed=${await disposed}`,
  ].join("\n");
}

/** Exercises active client review detail request identities. */
function runReviewDetailRoutesCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<{
    workspace: string;
    transform: string;
    changeKey: string;
    changePage: number;
    locationKey: string;
    locationContext: number;
    validationKey: string;
  }>(input, "review routes");
  const previousWorkspace = state.selectedWorkspaceId;
  const previousTransform = state.selectedTransformId;
  try {
    state.selectedWorkspaceId = authored.workspace;
    state.selectedTransformId = authored.transform;
    const page = reviewPageRoute();
    const change = reviewChildrenRoute(
      authored.changeKey,
      undefined,
      "all",
      authored.changePage);
    const location = reviewNodeRoute(authored.locationKey);
    const locationContext = reviewNodeRoute(
      authored.locationKey,
      authored.locationContext);
    const validation = reviewChildrenRoute(
      authored.validationKey);
    const decisions = reviewDecisionsRoute();
    const decision = reviewDecisionRoute(authored.changeKey);
    return `page=${page}\nchange=${change}\nlocation=${location}\nlocationContext=${locationContext}\nvalidation=${validation}\ndecisions=${decisions}\ndecision=${decision}`;
  }
  finally {
    state.selectedWorkspaceId = previousWorkspace;
    state.selectedTransformId = previousTransform;
  }
}

/** Verifies bulk and individual review expansion request counts and cache ownership. */
async function runReviewDetailRequestsCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    workspace: string;
    transform: string;
    syntheticLocationKey: string;
    locations: Record<string, any>;
    change: any;
    pageResponse: any;
    changeNodeResponse: any;
    changeChildResponses: any[];
    groupChildResponses: any[];
    validationChildResponse: any;
    locationResponse: any;
  }>(input, "review request script");
  const previousWorkspace = state.selectedWorkspaceId;
  const previousTransform = state.selectedTransformId;
  const previousPage = state.activePage;
  const previousFetch = globalThis.fetch;
  const previousAnimationFrame = globalThis.requestAnimationFrame;
  const requests: string[] = [];
  let resolveLocationRequest: (response: Response) => void;
  const locationRequest = new Promise<Response>(resolve => {
    resolveLocationRequest = resolve;
  });
  const locations = authored.locations;
  const locationNode = authored.locationResponse;
  const changeNode = authored.changeNodeResponse;
  const changeChildPage = (cursor: string | null) => {
    return authored.changeChildResponses.find(response =>
      String(response.cursor ?? "") === String(cursor ?? ""))
      ?? authored.changeChildResponses[0];
  };
  const groupChildPage = (cursor: string | null) => {
    return authored.groupChildResponses.find(candidate =>
      String(candidate.cursor ?? "") === String(cursor ?? ""))
      ?? authored.groupChildResponses[0];
  };
  const change = {
    ...authored.change,
    locationKeys: Object.keys(locations),
    locations: Object.values(locations),
  } satisfies ReviewChangeGroup;
  const isChildRequest = (route: string, parentKey: string) =>
    route.includes(`/review/children/${encodeURIComponent(parentKey)}?`);
  try {
    state.selectedWorkspaceId = authored.workspace;
    state.selectedTransformId = authored.transform;
    globalThis.requestAnimationFrame = callback => {
      callback(0);
      return 1;
    };
    globalThis.fetch = async input => {
      const route = String(input);
      requests.push(route);
      if (route.endsWith("/review/page")) {
        return Response.json(authored.pageResponse);
      }
      if (isChildRequest(route, change.key)) {
        const cursor = new URL(route, "http://localhost").searchParams.get("cursor");
        return Response.json(changeChildPage(cursor));
      }
      if (isChildRequest(route, authored.groupChildResponses[0].parentKey)) {
        const cursor = new URL(route, "http://localhost").searchParams.get("cursor");
        return Response.json(groupChildPage(cursor));
      }
      if (isChildRequest(route, authored.validationChildResponse.parentKey)) {
        return Response.json(authored.validationChildResponse);
      }
      if (route.includes("/review/nodes/")
        && route.includes(encodeURIComponent(change.key))) {
        return Response.json(changeNode);
      }
      const location = route.includes("/review/nodes/")
        ? locations[authored.locationResponse.location.key]
        : null;
      if (location) return locationRequest;
      return Response.json(locationNode);
    };
    const bulkResource = createReviewPage();
    state.activePage = bulkResource;
    const bulkSession = activePageSession(bulkResource);
    const materializedKey = reviewLocationKey(change.key, change.locations[0]);
    const suppressedKey = reviewLocationKey(change.key, change.locations[1]);
    const explicitKey = reviewLocationKey(change.key, { key: authored.syntheticLocationKey });
    bulkSession.reviewExpansion.expandBulkChange(change.key);
    const materialized = bulkSession.reviewExpansion.materialize(change.key, materializedKey);
    const evicted = bulkSession.reviewExpansion.evictMaterialized(change.key, materializedKey);
    const rematerialized = bulkSession.reviewExpansion.materialize(change.key, materializedKey);
    bulkSession.reviewExpansion.openLocation(change.key, suppressedKey);
    bulkSession.reviewExpansion.collapseLocation(change.key, suppressedKey);
    bulkSession.reviewExpansion.openLocation(change.key, explicitKey);
    const explicitEvicted = bulkSession.reviewExpansion.evictMaterialized(change.key, explicitKey);
    const bulkState = `intent=${bulkSession.reviewExpansion.isBulkChangeExpanded(change.key)} `
      + `materialized=${materialized} evicted=${evicted} rematerialized=${rematerialized} `
      + `suppressed=${bulkSession.reviewExpansion.isLocationSuppressed(suppressedKey)} `
      + `explicitRetained=${!explicitEvicted && bulkSession.reviewExpansion.isLocationExpanded(explicitKey)}`;
    const navigationSnapshot = captureReviewNavigationSnapshot(bulkResource);
    const restoredResource = createReviewPage("review-restored");
    restoreReviewNavigationSnapshot(navigationSnapshot, restoredResource);
    const restoredSession = activePageSession(restoredResource);
    const bulkSnapshot = `intent=${restoredSession.reviewExpansion.bulkChangeCount} `
      + `materialized=${restoredSession.reviewExpansion.materializedLocationKeys.size} `
      + `suppressed=${restoredSession.reviewExpansion.isLocationSuppressed(suppressedKey)} `
      + `materializedSaved=${restoredSession.reviewExpansion.isLocationExpanded(materializedKey)}`;
    restoredResource.dispose();
    const bulkCollapsed = collapseReviewLocationDiffs(change.key);
    const bulkRetainedDetails = bulkResource.details.size;
    bulkResource.dispose();
    requests.length = 0;
    const changeResource = createReviewPage();
    state.activePage = changeResource;
    await changeResource.load();
    requests.length = 0;
    await loadReviewNode(changeResource as any, change.key);
    const firstChangePage = await loadReviewChildPage(
      changeResource as any,
      "change",
      change.key);
    const secondChangePage = await loadReviewChildPage(
      changeResource as any,
      "change",
      change.key,
      firstChangePage.nextCursor);
    const changeRequests = requests.filter(route =>
      isChildRequest(route, change.key)).length;
    const changeDetails = [...changeResource.details.keys()].filter(key =>
      key.startsWith("children:change:") || key.startsWith("node:")).length;
    changeResource.dispose();
    requests.length = 0;
    const groupResource = createReviewPage();
    state.activePage = groupResource;
    await groupResource.load();
    requests.length = 0;
    const firstGroupPage = await loadReviewChildPage(
      groupResource as any,
      "group",
      authored.groupChildResponses[0].parentKey);
    const secondGroupPage = await loadReviewChildPage(
      groupResource as any,
      "group",
      authored.groupChildResponses[0].parentKey,
      firstGroupPage.nextCursor);
    const groupRequests = requests.filter(route =>
      isChildRequest(route, authored.groupChildResponses[0].parentKey)).length;
    const groupChangeRequests = requests.filter(route =>
      isChildRequest(route, change.key)).length;
    const groupDetails = [...groupResource.details.keys()].filter(key =>
      key.startsWith("children:group:")).length;
    groupResource.dispose();
    requests.length = 0;
    const singleResource = createReviewPage();
    state.activePage = singleResource;
    await singleResource.load();
    const location = locations[authored.locationResponse.location.key];
    const locationKey = reviewLocationKey(change.key, location);
    activePageSession(singleResource).reviewExpansion.openLocation(change.key, locationKey);
    const firstLocationLoad = ensureReviewLocation(locationKey, location);
    await Promise.resolve();
    const secondLocationLoad = ensureReviewLocation(locationKey, location);
    await Promise.resolve();
    const inFlightLocationRequests = requests.filter(route =>
      route.includes("/review/nodes/")).length;
    resolveLocationRequest!(Response.json(locationNode));
    const sharedLocationResults = await Promise.all([firstLocationLoad, secondLocationLoad]);
    await singleResource.load();
    collapseReviewLocationDiffs(change.key);
    activePageSession(singleResource).reviewExpansion.openLocation(change.key, locationKey);
    const revisitResult = await ensureReviewLocation(locationKey, location);
    const revisitLocationRequests = requests.filter(route =>
      route.includes("/review/nodes/")).length;
    const singleChangeRequests = requests.filter(route =>
      isChildRequest(route, change.key)).length;
    const singleLocationRequests = requests.filter(route =>
      route.includes("/review/nodes/")).length;
    const singleCachedLocations = [...singleResource.details.keys()].filter(key => key.startsWith("location:")).length;
    singleResource.dispose();
    requests.length = 0;
    const validationResource = createReviewPage();
    state.activePage = validationResource;
    await loadReviewChildPage(
      validationResource as any,
      "validation-group",
      authored.validationChildResponse.parentKey);
    const validationRequests = requests.filter(route =>
      isChildRequest(route, authored.validationChildResponse.parentKey)).length;
    const validationDetails = [...validationResource.details.keys()].filter(key =>
      key.startsWith("children:validation-group:")).length;
    validationResource.dispose();
    return [
      `bulkState:${bulkState}`,
      `bulkSnapshot:${bulkSnapshot}`,
      `collapse:changed=${bulkCollapsed} retainedDetails=${bulkRetainedDetails}`,
      `change:requests=${changeRequests} locations=${firstChangePage.items.length + secondChangePage.items.length} cachedDetails=${changeDetails}`,
      `group:requests=${groupRequests} changeRequests=${groupChangeRequests} locations=${firstGroupPage.items.length + secondGroupPage.items.length} cachedDetails=${groupDetails}`,
      `single:changeRequests=${singleChangeRequests} locationRequests=${singleLocationRequests} inflightRequests=${inFlightLocationRequests} revisitRequests=${revisitLocationRequests} sharedResults=${sharedLocationResults.join(",")} revisitResult=${revisitResult} cachedLocations=${singleCachedLocations}`,
      `validation:requests=${validationRequests} cachedDetails=${validationDetails}`,
    ].join("\n");
  }
  finally {
    globalThis.fetch = previousFetch;
    if (previousAnimationFrame) globalThis.requestAnimationFrame = previousAnimationFrame;
    else delete (globalThis as any).requestAnimationFrame;
    state.selectedWorkspaceId = previousWorkspace;
    state.selectedTransformId = previousTransform;
    state.activePage = previousPage;
  }
}

/** Verifies shared review-entry expansion state across arbitrary children. */
function runReviewEntryExpansionCase(input: DashboardTestInput): string {
  const previousPage = state.activePage;
  const resource = createReviewPage();
  const finding = parseScenarioInput<TransformReviewValidationFinding>(
    input, "review finding");
  try {
    state.activePage = resource;
    const expandedSession = activePageSession(resource);
    const childKeys = finding.groups.map(group => group.scopeKey);
    setReviewEntryExpansionState(
      finding.scopeKey,
      childKeys,
      expandedSession.expandedReviewFindingKeys,
      expandedSession.expandedReviewFindingGroupKeys,
      false);
    const expanded = expandedSession.expandedReviewFindingKeys.has(finding.scopeKey)
      && finding.groups.every(group =>
        expandedSession.expandedReviewFindingGroupKeys.has(group.scopeKey));
    const collapsedSession = activePageSession(resource);
    setReviewEntryExpansionState(
      finding.scopeKey,
      childKeys,
      collapsedSession.expandedReviewFindingKeys,
      collapsedSession.expandedReviewFindingGroupKeys,
      true);
    const outerRetained = collapsedSession.expandedReviewFindingKeys.has(finding.scopeKey);
    const childrenCollapsed = finding.groups.every(group =>
      !collapsedSession.expandedReviewFindingGroupKeys.has(group.scopeKey));
    return [
      `expanded=${expanded}`,
      `outerRetained=${outerRetained}`,
      `childrenCollapsed=${childrenCollapsed}`,
    ].join("\n");
  }
  finally {
    resource.dispose();
    state.activePage = previousPage;
  }
}

/** Verifies compact Review wire keys reconstruct exact runtime identities and line totals. */
function runReviewWireNormalizationCase(input: DashboardTestInput): string {
  const wire = parseScenarioInput<TransformReviewPageIndex>(input, "review index");
  const detail = parseScenarioInput<ReviewChangeHydration>(input, "review hydration");
  const fallbackFile = parseScenarioInput<any>(input, "fallback file");
  const authored = parseScenarioInput<any>(input, "review normalization");
  const normalized = normalizeReviewPageIndex(wire);
  const rootProjection = reviewIndexProjection(normalized);
  const projection = reviewIndexProjection(
    normalized, { [authored.changeKey]: detail });
  const change = projection.groups[0].changes[0];
  const stats = reviewChangeDiffStats(change);
  let fastPathLoadedPatch = false;
  const persistedTotals = reviewLocationDiffLineTotals(
    authored.persistedCounts,
    () => {
      fastPathLoadedPatch = true;
      return null;
    });
  const fallbackTotals = reviewLocationDiffLineTotals(
    authored.fallbackCounts,
    () => fallbackFile);
  return [
    `groupKey=${projection.groups[0].key}`,
    `groupFiles=${projection.groups[0].stats.fileCount}`,
    `changeKey=${change.key}`,
    `locationKeys=${change.locations.map(location => location.key).join(",")}`,
    `lines=${change.locations.map(location => location.line).join(",")}`,
    `totals=+${stats.added} -${stats.removed} files=${stats.files} changes=${stats.changes}`,
    `targetA=${change.targetStats[authored.targetId].locationCount}/${change.targetStats[authored.targetId].addedLineCount}/${change.targetStats[authored.targetId].deletedLineCount}`,
    `rootLocations=${rootProjection.groups[0].changes[0].locations.length}`,
    `rootLoaded=${rootProjection.groups[0].changes[0].detailLoaded}`,
    `persistedTotals=+${persistedTotals.added} -${persistedTotals.removed} loadedPatch=${fastPathLoadedPatch}`,
    `fallbackTotals=+${fallbackTotals.added} -${fallbackTotals.removed}`,
  ].join("\n");
}

/** Projects authored fixed-height viewport inputs into deterministic row windows. */
function runVirtualRowWindowCase(input): string {
  return (input.windows ?? []).map(window => {
    const result = fixedRowWindow(
      window.count,
      window.viewportStart,
      window.viewportHeight,
      window.rowHeight,
      window.overscanPixels);
    return `${window.id}: rows=${result.start}-${result.end} before=${result.beforePixels} after=${result.afterPixels}`;
  }).join("\n");
}

/** Verifies bounded changed-line pairing without presentation-only character diffing. */
function runDiffLinePairingCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<{
    generatedCount: number;
    generatedNameTemplate: string;
    generatedRemovedLineTemplate: string;
    generatedAddedLineTemplate: string;
    generatedOldPrefix: string;
    generatedNewPrefix: string;
    fallbackCount: number;
    fallbackAnchorIndex: number;
    fallbackAnchor: string;
    fallbackOldPrefix: string;
    fallbackNewPrefix: string;
    removedLineTemplate: string;
    addedLineTemplate: string;
    boundedLength: number;
    boundedToken: string;
    paddedOld: string;
    paddedNew: string;
    authoritativeRegions: any[];
    shiftedRegions: any[];
    paddedRegions: any[];
  }>(input, "diff parameters");
  /** Reads one authored diff patch. */
  const patch = (name: string) => requireScenarioInput(input, `patch ${name}`).text;
  /** Expands authored placeholders in a diff template. */
  const renderTemplate = (
    template: string,
    values: Record<string, string | number>,
  ) => Object.entries(values).reduce(
    (rendered, [name, value]) => rendered.replaceAll(`{${name}}`, String(value)),
    template);
  const versionRows = parseUnifiedDiffPatch(patch("version"));
  const pathRows = parseUnifiedDiffPatch(patch("path"));
  const generatedPathRows = parseUnifiedDiffPatch(patch("generated path"));
  const longGeneratedPathRows = parseUnifiedDiffPatch(patch("long generated path"));
  const generatedNames = Array.from(
    { length: authored.generatedCount },
    (_, index) => renderTemplate(authored.generatedNameTemplate, { index }));
  const generatedRemoved = generatedNames.map(name =>
    renderTemplate(authored.generatedRemovedLineTemplate, {
      prefix: authored.generatedOldPrefix,
      name,
    })).join("\n");
  const generatedAdded = generatedNames.map(name =>
    renderTemplate(authored.generatedAddedLineTemplate, {
      prefix: authored.generatedNewPrefix,
      name,
    })).join("\n");
  const generatedBlockRows = parseUnifiedDiffPatch(renderTemplate(
    patch("generated block template"), {
      count: authored.generatedCount,
      removed: generatedRemoved,
      added: generatedAdded,
    }), [{
    oldStart: 1,
    oldCount: authored.generatedCount,
    newStart: 1,
    newCount: authored.generatedCount,
  }]);
  const generatedBlockHighlights = countFactlessHighlights(generatedBlockRows);
  const anchoredRows = parseUnifiedDiffPatch(patch("anchored lines"));
  const anchoredPairs = alignSideBySideDiffRows(
    anchoredRows.filter(row => row.kind === "removed" || row.kind === "added"))
    .map(row => `${row.old?.text?.split("/").at(-1) ?? "<blank>"}|${row.new?.text?.split("/").at(-1) ?? "<blank>"}`);
  const multiIslandRows = parseUnifiedDiffPatch(patch("multi island"));
  const unequalRows = parseUnifiedDiffPatch(patch("unequal"));
  const whitespaceRows = parseUnifiedDiffPatch(patch("whitespace"));
  const noteRows = parseUnifiedDiffPatch(patch("note"));
  const authoritativeRows = parseUnifiedDiffPatch(
    patch("authoritative"), authored.authoritativeRegions);
  const shiftedRows = parseUnifiedDiffPatch(
    patch("shifted"), authored.shiftedRegions);
  const paddedRows = parseUnifiedDiffPatch(
    renderTemplate(patch("single line template"), {
      old: authored.paddedOld,
      new: authored.paddedNew,
    }), authored.paddedRegions);
  const fallbackRemoved = Array.from(
    { length: authored.fallbackCount },
    (_, index) => index === authored.fallbackAnchorIndex
      ? authored.fallbackAnchor
      : `${authored.fallbackOldPrefix}${index}`);
  const fallbackAdded = Array.from(
    { length: authored.fallbackCount },
    (_, index) => index === authored.fallbackAnchorIndex
      ? authored.fallbackAnchor
      : `${authored.fallbackNewPrefix}${index}`);
  const fallbackRows = parseUnifiedDiffPatch(
    renderTemplate(patch("fallback template"), {
      count: authored.fallbackCount,
      removed: fallbackRemoved.map(line =>
        renderTemplate(authored.removedLineTemplate, { line })).join("\n"),
      added: fallbackAdded.map(line =>
        renderTemplate(authored.addedLineTemplate, { line })).join("\n"),
    }),
    [{
      oldStart: 1,
      oldCount: authored.fallbackCount,
      newStart: 1,
      newCount: authored.fallbackCount,
    }]);
  const fallbackAnchors = fallbackRows.filter(row => row.text === authored.fallbackAnchor);
  const longValue = authored.boundedToken.repeat(authored.boundedLength);
  const boundedRows = parseUnifiedDiffPatch(
    renderTemplate(patch("bounded template"), { value: longValue }));
  const sideBySideRows = alignSideBySideDiffRows(
    unequalRows.filter(row => row.kind === "removed" || row.kind === "added"));
  const addedOnlyRows = parseUnifiedDiffPatch(patch("added only"));
  const removedOnlyRows = parseUnifiedDiffPatch(patch("removed only"));
  return [
    "# version",
    ...formatFactlessRows(versionRows),
    "# path",
    ...formatFactlessRows(pathRows),
    "# generated-path",
    ...formatFactlessRows(generatedPathRows),
    "# long-generated-path",
    ...formatFactlessRows(longGeneratedPathRows),
    `generatedBlockHighlights=${generatedBlockHighlights}`,
    "# anchored-lines",
    ...anchoredPairs,
    "# multi-island",
    ...formatFactlessRows(multiIslandRows),
    "# unequal",
    ...formatFactlessRows(unequalRows),
    "# whitespace",
    ...formatFactlessRows(whitespaceRows),
    `whitespaceGlyphs=${visibleDiffWhitespace(" \t")}`,
    "# note",
    ...formatFactlessRows(noteRows),
    "# authoritative",
    ...formatFactlessRows(authoritativeRows),
    `regionRuns=${authoritativeRows
      .filter(row => row.editRegion)
      .map(row => `${row.kind}:${row.editRegion.ordinal}:${row.editRegion.start ? "s" : ""}${row.editRegion.end ? "e" : ""}`)
      .join("|")}`,
    `regionMetadata=${authoritativeRows
      .filter(row => row.editRegion?.start)
      .map(row => `${row.editRegion.ordinal + 1}/${row.editRegion.total}:+${row.editRegion.newCount}−${row.editRegion.oldCount}`)
      .join("|")}`,
    "# shifted",
    ...formatFactlessRows(shiftedRows),
    "# padding",
    `factlessHighlights=${countFactlessHighlights(paddedRows)}`,
    "# fallback",
    `anchorPreserved=${fallbackAnchors.length > 0}`,
    `factlessHighlights=${countFactlessHighlights(fallbackRows)}`,
    "# bounded",
    ...formatFactlessRows(boundedRows),
    "# side-by-side",
    ...sideBySideRows.map(row =>
      `${row.old?.text ?? "<blank>"} | ${row.new?.text ?? "<blank>"}`),
    `mixedTwoSided=${hasTwoSidedDiffChanges(unequalRows)}`,
    `addedOnlyTwoSided=${hasTwoSidedDiffChanges(addedOnlyRows)}`,
    `removedOnlyTwoSided=${hasTwoSidedDiffChanges(removedOnlyRows)}`,
  ].join("\n");
}

/** Verifies shared aggregate requests honor their concurrency bound. */
async function runBoundedRequestsCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{ requestCount: number }>(
    input, "request limits");
  let active = 0;
  let maximum = 0;
  let completed = 0;
  await runBoundedRequests(
    Array.from({ length: authored.requestCount }, (_, index) => index),
    async () => {
      active++;
      maximum = Math.max(maximum, active);
      await Promise.resolve();
      active--;
      completed++;
    });
  return `maximum=${maximum}\ncompleted=${completed}`;
}

/** Verifies viewport hydration deduplication, concurrency, and generation cancellation. */
async function runBoundedViewportHydrationCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    options: any;
    focus: string[];
    resolve: string[];
  }>(input, "viewport script");
  const active = new Set<string>();
  const started: string[] = [];
  const committed: string[] = [];
  const evicted: string[] = [];
  const resolvers = new Map<string, (loaded: boolean) => void>();
  let maximum = 0;
  const hydrator = new BoundedViewportHydrator<string, string>({
    ...authored.options,
    root: () => null,
    enabled: () => false,
    lists: () => [],
    includeList: () => false,
    key: () => null,
    context: key => key,
    canPrefetch: key => !active.has(key) && !committed.includes(key),
    prefetch: key => {
      active.add(key);
      started.push(key);
      maximum = Math.max(maximum, active.size);
      return new Promise<boolean>(resolve => {
        resolvers.set(key, resolve);
      }).finally(() => active.delete(key));
    },
    canMaterialize: () => true,
    materialize: () => {},
    canRetain: () => true,
    hydrated: key => committed.push(key),
    evict: key => evicted.push(key),
  });
  for (const key of authored.focus) hydrator.focus(key);
  const initial = started.join(",");
  resolvers.get(authored.resolve[0])!(true);
  await new Promise<void>(resolve => setImmediate(resolve));
  const afterFirst = started.join(",");
  hydrator.pause();
  for (const key of authored.resolve.slice(1)) resolvers.get(key)!(true);
  await new Promise<void>(resolve => setImmediate(resolve));
  return [
    `initial=${initial}`,
    `afterFirst=${afterFirst}`,
    `maximum=${maximum}`,
    `committed=${committed.join(",")}`,
    `evicted=${evicted.sort().join(",")}`,
  ].join("\n");
}

/** Verifies optimistic preference ordering, stale-response rejection, and failure recovery. */
async function runDashboardPreferencesCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    initial: any;
    patches: any[];
    responses: any[];
    failure: { error: string; message: string; status: number };
  }>(input, "preference script");
  const previousFetch = globalThis.fetch;
  const previousWarn = console.warn;
  const previousPreferences = state.userPreferences;
  const initial = authored.initial;
  const writes: string[] = [];
  const applied: string[] = [];
  let writeCount = 0;
  const format = preferences => [
    preferences.showReviewContext,
    preferences.showMultipleCompactExamples,
    preferences.showDiffWhitespace,
    preferences.showDiffEditRegions,
    preferences.showDiffEvidence,
    preferences.showPerTargetOutcomes,
  ].map(value => value ? "1" : "0").join("");
  try {
    state.userPreferences = initial;
    console.warn = () => {};
    globalThis.fetch = async (_input, init) => {
      const method = init?.method ?? "GET";
      if (method === "PUT") {
        writeCount++;
        writes.push(String(init?.body ?? ""));
        if (writeCount === authored.responses.length + 1) {
          return Response.json(
            { error: authored.failure.error, message: authored.failure.message },
            { status: authored.failure.status });
        }
        return Response.json(authored.responses[writeCount - 1]);
      }
      return Response.json(initial);
    };
    const onApplied = (preferences, previous) =>
      applied.push(`${format(previous)}>${format(preferences)}`);
    await Promise.all([
      updateDashboardUserPreferences(
        authored.patches[0],
        onApplied),
      updateDashboardUserPreferences(
        authored.patches[1],
        onApplied),
    ]);
    const orderedState = format(state.userPreferences);
    await updateDashboardUserPreferences(
      authored.patches[2],
      onApplied);
    return [
      `writes=${writes.join("|")}`,
      `applied=${applied.join("|")}`,
      `orderedState=${orderedState}`,
      `recoveredState=${format(state.userPreferences)}`,
    ].join("\n");
  }
  finally {
    globalThis.fetch = previousFetch;
    console.warn = previousWarn;
    state.userPreferences = previousPreferences;
  }
}

/** Verifies mutation headers/bodies and structured API error parsing. */
async function runDashboardApiCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    requests: Array<{ kind: "put" | "delete" | "post"; path: string; action: string; body?: unknown }>;
    errors: Record<string, { type: string; status: number; statusText: string; error?: string; message: string }>;
  }>(input, "api script");
  const previousFetch = globalThis.fetch;
  const requests: string[] = [];
  try {
    globalThis.fetch = async (input, init) => {
      const path = String(input);
      const headers = new Headers(init?.headers);
      requests.push([
        init?.method ?? "GET",
        path,
        headers.get(browserActionHeader) ?? "<none>",
        headers.get("Content-Type") ?? "<none>",
        init?.body == null ? "<none>" : String(init.body),
      ].join(":"));
      const scriptedError = authored.errors[path];
      if (scriptedError?.type === "json") {
        return Response.json(
          { error: scriptedError.error, message: scriptedError.message },
          { status: scriptedError.status, statusText: scriptedError.statusText });
      }
      if (scriptedError?.type === "text") {
        return new Response(scriptedError.message, {
          status: scriptedError.status,
          statusText: scriptedError.statusText,
        });
      }
      return Response.json({ ok: true });
    };
    for (const request of authored.requests) {
      if (request.kind === "put") {
        await putJson(request.path, request.action, request.body);
      }
      else if (request.kind === "delete") {
        await deleteJson(request.path, request.action, request.body);
      }
      else if (request.kind === "post") {
        await postActionJson(request.path, request.action, request.body);
      }
      else throw new Error(`Unsupported dashboard request kind '${request.kind}'.`);
    }
    const formatError = async (path: string) => {
      try {
        await getJson(path);
        return "none";
      }
      catch (error) {
        return error instanceof DashboardApiError
          ? `${error.status}:${error.code || "<none>"}:${error.message}`
          : String(error);
      }
    };
    return [
      ...requests,
      `jsonError=${await formatError(Object.keys(authored.errors).find(path => authored.errors[path].type === "json")!)}`,
      `textError=${await formatError(Object.keys(authored.errors).find(path => authored.errors[path].type === "text")!)}`,
    ].join("\n");
  }
  finally {
    globalThis.fetch = previousFetch;
  }
}

/** Verifies weighted, entry, recency, and pinned cache bounds deterministically. */
function runWeightedLruCacheCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<{
    maxEntries: number;
    maxWeight: number;
    entries: Array<{ key: string; weight?: number; pinned?: boolean; unpin?: boolean }>;
  }>(input, "cache inputs");
  const evicted: string[] = [];
  const cache = new WeightedLruCache<string, number>({
    maxEntries: authored.maxEntries,
    maxWeight: authored.maxWeight,
    weight: value => value,
    evicted: key => evicted.push(key),
  });
  for (const entry of authored.entries.slice(0, -1)) {
    if (entry.unpin) cache.pin(entry.key, false);
    else cache.set(entry.key, entry.weight!, entry.pinned);
  }
  const bounded = cache.getStatistics();
  const pinnedEntry = authored.entries.at(-1)!;
  cache.set(pinnedEntry.key, pinnedEntry.weight!, pinnedEntry.pinned);
  const pinned = cache.getStatistics();
  cache.pin(pinnedEntry.key, false);
  const released = cache.getStatistics();
  return [
    `bounded=${bounded.entryCount}/${bounded.totalWeight}/${bounded.pinnedCount}`,
    `pinned=${pinned.entryCount}/${pinned.totalWeight}/${pinned.pinnedCount}`,
    `released=${released.entryCount}/${released.totalWeight}/${released.pinnedCount}`,
    `evicted=${evicted.join(",")}`,
  ].join("\n");
}

/** Verifies directional windows, bounded materialization, and disabled-state reconciliation. */
async function runDirectionalViewportHydrationCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    viewportHeight: number;
    itemCount: number;
    itemHeight: number;
    scrollTop: number;
    focusKey: string;
    suppressKey: string;
    options: any;
  }>(input, "viewport inputs");
  const previousWindow = globalThis.window;
  const previousAnimationFrame = globalThis.requestAnimationFrame;
  const previousCancelAnimationFrame = globalThis.cancelAnimationFrame;
  const frames: FrameRequestCallback[] = [];
  let enabled = true;
  let scrollTop = 0;
  const prefetched = new Set<string>();
  const prefetchOrder: string[] = [];
  const materialized = new Set<string>();
  const evicted: string[] = [];
  const suppressed = new Set<string>();
  const root = {
    get scrollTop() { return scrollTop; },
    set scrollTop(value: number) { scrollTop = value; },
    addEventListener() {},
    removeEventListener() {},
    getBoundingClientRect: () => ({
      top: 0,
      bottom: authored.viewportHeight,
      height: authored.viewportHeight,
    }),
  } as unknown as HTMLElement;
  const items = Array.from({ length: authored.itemCount }, (_, index) => ({
    getBoundingClientRect: () => ({
      top: index * authored.itemHeight - scrollTop,
      bottom: (index + 1) * authored.itemHeight - scrollTop,
      height: authored.itemHeight,
    }),
    dataset: { key: String(index) },
  })) as unknown as HTMLElement[];
  const list = {
    checkVisibility: () => true,
    getBoundingClientRect: () => ({
      top: -scrollTop,
      bottom: authored.itemCount * authored.itemHeight - scrollTop,
      height: authored.itemCount * authored.itemHeight,
    }),
    children: {
      length: items.length,
      item: index => items[index] ?? null,
    },
  } as unknown as HTMLElement;
  const flush = async () => {
    while (frames.length > 0) frames.shift()!(0);
    await new Promise<void>(resolve => setImmediate(resolve));
    await new Promise<void>(resolve => setImmediate(resolve));
  };
  try {
    globalThis.window = {
      addEventListener() {},
      removeEventListener() {},
    } as any;
    globalThis.requestAnimationFrame = callback => {
      frames.push(callback);
      return frames.length;
    };
    globalThis.cancelAnimationFrame = () => {};
    const hydrator = new BoundedViewportHydrator<string, string>({
      ...authored.options,
      root: () => root,
      enabled: () => enabled,
      lists: () => [list],
      includeList: () => true,
      key: item => String((item as any).dataset.key),
      context: key => key,
      canPrefetch: key => !prefetched.has(key),
      prefetch: async key => {
        prefetchOrder.push(key);
        prefetched.add(key);
        return true;
      },
      canMaterialize: key => !materialized.has(key) && !suppressed.has(key),
      materialize: key => { materialized.add(key); },
      canRetain: key => materialized.has(key) && !suppressed.has(key),
      hydrated: () => {},
      evict: key => {
        materialized.delete(key);
        evicted.push(key);
      },
    });
    hydrator.refresh();
    await flush();
    const initial = {
      prefetched: [...prefetched].join(","),
      materialized: [...materialized].join(","),
    };
    scrollTop = authored.scrollTop;
    hydrator.schedule();
    await flush();
    const forward = {
      direction: hydrator.direction,
      ahead: hydrator.aheadViewports,
      prefetched: [...prefetched].join(","),
      materialized: [...materialized].join(","),
      evicted: [...evicted].join(","),
    };
    hydrator.focus(authored.focusKey);
    await flush();
    const focused = [...materialized].join(",");
    const focusedCount = materialized.size;
    suppressed.add(authored.suppressKey);
    hydrator.schedule();
    await flush();
    const afterSuppression = [...materialized].join(",");
    enabled = false;
    hydrator.refresh();
    const disabledCount = materialized.size;
    enabled = true;
    hydrator.refresh();
    await flush();
    return [
      `initialPrefetched=${initial.prefetched}`,
      `initialMaterialized=${initial.materialized}`,
      `forwardDirection=${forward.direction}`,
      `forwardAhead=${forward.ahead}`,
      `forwardPrefetched=${forward.prefetched}`,
      `forwardMaterialized=${forward.materialized}`,
      `evicted=${forward.evicted}`,
      `focusedMaterialized=${focused}`,
      `focusedCount=${focusedCount}`,
      `afterSuppression=${afterSuppression}`,
      `disabledMaterialized=${disabledCount}`,
      `rematerialized=${[...materialized].join(",")}`,
      `prefetchOrder=${prefetchOrder.join(",")}`,
    ].join("\n");
  }
  finally {
    globalThis.window = previousWindow;
    if (previousAnimationFrame) globalThis.requestAnimationFrame = previousAnimationFrame;
    else delete (globalThis as any).requestAnimationFrame;
    if (previousCancelAnimationFrame) globalThis.cancelAnimationFrame = previousCancelAnimationFrame;
    else delete (globalThis as any).cancelAnimationFrame;
  }
}

/** Verifies cache coalescing, invalidation thresholds, and transform ownership. */
async function runTransformResourceCacheCase(input: DashboardTestInput): Promise<string> {
  const authored = parseScenarioInput<{
    first: { workspace: string; transform: string; name: string; lastEventSequence: number };
    invalidation: { resources: string[]; sequence: number };
    staleSequence: number;
    second: { workspace: string; transform: string; name: string; lastEventSequence: number };
    foreignSequence: number;
  }>(input, "cache script");
  const previousFetch = globalThis.fetch;
  const previousWorkspace = state.selectedWorkspaceId;
  const previousTransform = state.selectedTransformId;
  let lastEventSequence = authored.first.lastEventSequence;
  let requestCount = 0;
  try {
    state.selectedWorkspaceId = authored.first.workspace;
    state.selectedTransformId = authored.first.transform;
    resetCurrentTransformResourceCache(authored.first.workspace, authored.first.transform);
    globalThis.fetch = async () => {
      requestCount++;
      return Response.json({
        operation: "target-progress",
        transformId: state.selectedTransformId,
        transformName: authored.first.name,
        lastEventSequence,
      });
    };
    const [first, second] = await Promise.all([
      loadCachedTargetProgress(),
      loadCachedTargetProgress(),
    ]);
    const coalescedRequests = requestCount;
    const sharedResponse = first === second;
    await loadCachedTargetProgress();
    const cachedRequests = requestCount;
    invalidateCurrentTransformResourceCache(
      authored.invalidation.resources, authored.invalidation.sequence);
    lastEventSequence = authored.invalidation.sequence;
    await loadCachedTargetProgress();
    const invalidatedRequests = requestCount;
    rememberCurrentTransformResource("target-progress", {
      operation: "target-progress",
      transformId: authored.first.transform,
      transformName: authored.first.name,
      lastEventSequence: authored.staleSequence,
    });
    const retainedSequence = cachedTargetProgress()?.lastEventSequence;
    state.selectedWorkspaceId = authored.second.workspace;
    state.selectedTransformId = authored.second.transform;
    resetCurrentTransformResourceCache(authored.second.workspace, authored.second.transform);
    rememberCurrentTransformResource("target-progress", {
      operation: "target-progress",
      transformId: authored.first.transform,
      transformName: authored.second.name,
      lastEventSequence: authored.foreignSequence,
    });
    const foreignIgnored = cachedTargetProgress() === null;
    lastEventSequence = authored.second.lastEventSequence;
    await loadCachedTargetProgress();
    return [
      `coalesced=${coalescedRequests}:${sharedResponse}`,
      `cachedRequests=${cachedRequests}`,
      `invalidatedRequests=${invalidatedRequests}`,
      `retainedSequence=${retainedSequence}`,
      `foreignIgnored=${foreignIgnored}`,
      `currentTransform=${cachedTargetProgress()?.transformId}:${cachedTargetProgress()?.lastEventSequence}`,
    ].join("\n");
  }
  finally {
    globalThis.fetch = previousFetch;
    state.selectedWorkspaceId = previousWorkspace;
    state.selectedTransformId = previousTransform;
    resetCurrentTransformResourceCache(previousWorkspace, previousTransform);
  }
}

/** Verifies deterministic target mutations and Changes tree/filter projections. */
function runDashboardStateProjectionsCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<{
    initialTarget: Partial<TargetPageState>;
    targetActions: Array<{ name: string; value: unknown }>;
    pageSizes: unknown[];
    acceptedPages: Array<[unknown, number]>;
    files: any[];
    filters: Array<{ search: string; change: string; evidence: string }>;
    selectedFile: DiffFileSelection;
  }>(input, "state projections");
  const previousSearch = state.diffSearch;
  const previousChange = state.diffChangeFilter;
  const previousEvidence = state.diffEvidenceFilter;
  const initialTarget = createTargetState(authored.initialTarget);
  const statusTarget = applyTargetFilterValue(
    initialTarget, authored.targetActions[0].name, authored.targetActions[0].value);
  const pageTarget = applyTargetFilterValue(
    statusTarget, authored.targetActions[1].name, authored.targetActions[1].value);
  const windowTarget = applyTargetFilterValue(
    pageTarget, authored.targetActions[2].name, authored.targetActions[2].value);
  const files = authored.files;
  try {
    const tree = buildDiffTree(files);
    state.diffSearch = authored.filters[0].search;
    state.diffChangeFilter = authored.filters[0].change;
    state.diffEvidenceFilter = authored.filters[0].evidence;
    const searchMatches = files.filter(diffFileMatchesFilters).map(file => file.targetId);
    state.diffSearch = authored.filters[1].search;
    state.diffChangeFilter = authored.filters[1].change;
    state.diffEvidenceFilter = authored.filters[1].evidence;
    const noEvidenceMatches = files.filter(diffFileMatchesFilters).map(file => file.filePath);
    state.diffSearch = authored.filters[2].search;
    state.diffEvidenceFilter = authored.filters[2].evidence;
    state.diffChangeFilter = authored.filters[2].change;
    const createdMatches = files.filter(diffFileMatchesFilters).map(file => file.filePath);
    const selected = evidenceSelectedDiffFile(
      authored.selectedFile,
      files);
    return [
      `targetStatus=${formatTargetState(statusTarget)}`,
      `targetPage=${formatTargetState(pageTarget)}`,
      `targetWindow=${formatTargetState(windowTarget)}`,
      `targetSizes=${authored.pageSizes.map(parseTargetPageSize).join("/")}`,
      `targetAcceptedPage=${authored.acceptedPages.map(([page, count]) => acceptedTargetPageIndex(page, count)).join("/")}`,
      `treeRoots=${tree.children.map(node => node.name).join(",")}`,
      `treeFirst=${firstDiffTreeFile(tree)?.filePath}`,
      `treeAncestors=${diffTreeAncestorPaths(files[1]).join("|")}`,
      `searchMatches=${searchMatches.join(",")}`,
      `noEvidenceMatches=${noEvidenceMatches.join(",")}`,
      `createdMatches=${createdMatches.join(",")}`,
      `selected=${selected?.targetId}:${selected?.filePath}`,
    ].join("\n");
  }
  finally {
    state.diffSearch = previousSearch;
    state.diffChangeFilter = previousChange;
    state.diffEvidenceFilter = previousEvidence;
  }
}

/** Formats factless changed rows without presentation-only character highlighting. */
function formatFactlessRows(rows): string[] {
  return rows
    .filter(row => row.kind === "removed" || row.kind === "added")
    .map(row => `${row.kind}:<whole>`);
}

/** Counts presentation highlights produced without authoritative facts. */
function countFactlessHighlights(rows): number {
  return rows
    .filter(row => row.kind === "removed" || row.kind === "added")
    .flatMap(row => diffCodeSegments(
      String(row.text ?? ""),
      [],
      row.kind,
      false))
    .filter(segment => segment.highlighted)
    .length;
}

/** Verifies lazy orchestration and source ownership constraints without a browser runtime. */
function runLazyDashboardSourcesCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<any>(input, "source selectors");
  const root = findRepositoryRoot(process.cwd());
  const sourceRoot = join(root, "src", "Compose.Cli", "dashboard", "src");
  const viewsRoot = resolve(sourceRoot, "views");
  const main = readFileSync(join(sourceRoot, "main.ts"), "utf8");
  const controller = readFileSync(join(sourceRoot, "app_controller.ts"), "utf8");
  const stateSource = readFileSync(join(sourceRoot, "state.ts"), "utf8");
  const sharedView = readFileSync(join(sourceRoot, "views", "view_shared.ts"), "utf8");
  const changesView = readFileSync(join(sourceRoot, "views", "changes.ts"), "utf8");
  const evidenceView = readFileSync(join(sourceRoot, "views", "evidence.ts"), "utf8");
  const healthView = readFileSync(join(sourceRoot, "views", "health.ts"), "utf8");
  const progressView = readFileSync(join(sourceRoot, "views", "progress.ts"), "utf8");
  const commandViewer = readFileSync(
    join(sourceRoot, "views", "command_viewer.ts"),
    "utf8");
  const uiSource = readFileSync(join(sourceRoot, "ui", "dashboard.ts"), "utf8");
  const reviewView = readFileSync(join(sourceRoot, "views", "review.ts"), "utf8");
  const reviewDecisionsView = readFileSync(
    join(sourceRoot, "views", "review_decisions.ts"),
    "utf8");
  const reviewPageLoad = reviewView.slice(
    reviewView.indexOf(authored.reviewPageStart),
    reviewView.indexOf(authored.reviewPageEnd));
  const deletedTransformCleanup = controller.slice(
    controller.indexOf(authored.deletedTransformStart),
    controller.indexOf(authored.deletedTransformEnd));
  const transformDeleteFlow = controller.slice(
    controller.indexOf(authored.transformDeleteStart),
    controller.indexOf(authored.transformDeleteEnd));
  const reviewState = readFileSync(join(sourceRoot, "state", "review.ts"), "utf8");
  const reviewTypes = readFileSync(join(sourceRoot, "types.ts"), "utf8");
  const diffSource = readFileSync(join(sourceRoot, "views", "diff.ts"), "utf8");
  const virtualRows = readFileSync(join(sourceRoot, "infrastructure", "virtualized_rows.ts"), "utf8");
  const dashboardServer = readFileSync(join(root, "src", "Compose.Cli", "dashboard.cs"), "utf8");
  const transformService = readFileSync(join(root, "src", "Compose", "transforms", "transform_service.cs"), "utf8");
  const workspaceCatalogStart = transformService.indexOf(authored.workspaceCatalogStart);
  const workspaceCatalogEnd = transformService.indexOf(authored.workspaceCatalogEnd);
  const workspaceCatalogMarkersValid = workspaceCatalogStart >= 0
    && workspaceCatalogEnd > workspaceCatalogStart;
  const workspaceCatalogPath = workspaceCatalogMarkersValid
    ? transformService.slice(workspaceCatalogStart, workspaceCatalogEnd)
    : "";
  const workspaceFastPathStart = dashboardServer.indexOf(authored.workspaceFastPathStart);
  const workspaceFastPathEnd = dashboardServer.indexOf(authored.workspaceFastPathEnd);
  const workspaceFastPathMarkersValid = workspaceFastPathStart >= 0
    && workspaceFastPathEnd > workspaceFastPathStart;
  const workspaceFastPath = workspaceFastPathMarkersValid
    ? dashboardServer.slice(workspaceFastPathStart, workspaceFastPathEnd)
    : "";
  const backendRoot = join(root, "src", "Compose", "transforms", "dashboard");
  const dashboardReviewBackend = readFileSync(join(backendRoot, "transform_dashboard_review.cs"), "utf8");
  const eventBackend = readFileSync(join(backendRoot, "transform_dashboard_events.cs"), "utf8");
  const evidenceBackend = readFileSync(join(root, "src", "Compose", "transforms", "transform_evidence_models.cs"), "utf8");
  const evidenceDetail = evidenceBackend.slice(
    evidenceBackend.indexOf(authored.evidenceDetailStart),
    evidenceBackend.indexOf(authored.evidenceDetailEnd));
  const viewRenderers = authored.viewRenderers
    .map((name, index) => readContainedViewModule(viewsRoot, name, `viewRenderers[${index}]`));
  const rendererNames = authored.rendererNames
    .map((name, index) => requireSafeModuleName(name, `rendererNames[${index}]`));
  const forbidden = authored.forbidden;
  const needles = authored.assertionNeedles;
  /** Reports whether source contains every authored selector. */
  const containsAll = (source: string, values: string[]) =>
    values.every(value => source.includes(value));
  /** Reports whether source excludes every authored selector. */
  const containsNone = (source: string, values: string[]) =>
    values.every(value => !source.includes(value));
  return [
    `bootstrapOnly=${containsAll(main, needles.bootstrapOnly.required) && containsNone(main, needles.bootstrapOnly.forbidden)}`,
    `oneActiveResource=${containsAll(stateSource, needles.oneActiveResource.required) && containsNone(stateSource, needles.oneActiveResource.forbidden)}`,
    `activeDomOnly=${containsAll(controller, needles.activeDomOnly.required)}`,
    `healthDeleteCleanup=${containsAll(deletedTransformCleanup, needles.healthDeleteCleanup.cleanupRequired)
      && containsNone(deletedTransformCleanup, needles.healthDeleteCleanup.cleanupForbidden)
      && containsAll(transformDeleteFlow, needles.healthDeleteCleanup.flowRequired)
      && containsNone(transformDeleteFlow, needles.healthDeleteCleanup.flowForbidden)}`,
    `deletePageOwnership=${containsAll(transformDeleteFlow, needles.deletePageOwnership.flowRequired)
      && containsAll(deletedTransformCleanup, needles.deletePageOwnership.cleanupRequired)}`,
    `emptyCatalogRefresh=${containsAll(controller, needles.emptyCatalogRefresh.required)}`,
    `actionErrorsUseDangerPresentation=${containsAll(controller, needles.actionErrorsUseDangerPresentation.required)}`,
    `evidenceEntryKinds=${containsAll(evidenceDetail, needles.evidenceEntryKinds.backendRequired)
      && containsAll(evidenceView, needles.evidenceEntryKinds.viewRequired)}`,
    `changesCompactMetadata=${containsAll(changesView, needles.changesCompactMetadata.required)
      && containsNone(changesView, needles.changesCompactMetadata.forbidden)}`,
    `pageRenderBoundaries=${viewRenderers.every((source, index) =>
      source.includes(needles.pageRenderBoundaries.template.replace("{name}", rendererNames[index]))
      && containsNone(source, needles.pageRenderBoundaries.forbidden))}`,
    `compactAvailability=${containsAll(sharedView, needles.compactAvailability.sharedRequired)
      && containsAll(controller, needles.compactAvailability.controllerRequired)
      && containsNone(controller, needles.compactAvailability.controllerForbidden)}`,
    `loadingUsesBusyPanelsWithoutMessages=${containsAll(sharedView, needles.loadingUsesBusyPanelsWithoutMessages.required)}`,
    `panelScopedAvailability=${containsAll(sharedView, needles.panelScopedAvailability.sharedRequired)
      && containsAll(controller, needles.panelScopedAvailability.controllerRequired)}`,
    `retainedEventControlsDuringFacetRetry=${containsAll(progressView, needles.retainedEventControlsDuringFacetRetry.required)
      && containsNone(progressView, needles.retainedEventControlsDuringFacetRetry.forbidden)}`,
    `batchedEvidenceEntry=${containsAll(evidenceView, needles.batchedEvidenceEntry.required)
      && containsNone(evidenceView, needles.batchedEvidenceEntry.forbidden)}`,
    `builtInDescriptorFallback=${containsAll(evidenceView, needles.builtInDescriptorFallback.required)}`,
    `atomicReviewPage=${containsAll(reviewPageLoad, needles.atomicReviewPage.reviewRequired)
      && containsNone(reviewPageLoad, needles.atomicReviewPage.reviewForbidden)
      && containsAll(dashboardServer, needles.atomicReviewPage.serverRequired)}`,
    `explicitReviewOperations=${containsAll(reviewDecisionsView, needles.explicitReviewOperations.decisionsRequired)
      && containsAll(reviewView, needles.explicitReviewOperations.reviewRequired)}`,
    `coalescedReviewRender=${containsAll(reviewView, needles.coalescedReviewRender.required)
      && containsNone(reviewView, needles.coalescedReviewRender.forbidden)}`,
    `structuredReviewErrors=${containsAll(reviewDecisionsView, needles.structuredReviewErrors.required)
      && containsNone(reviewDecisionsView, needles.structuredReviewErrors.forbidden)}`,
    `promptContextArtifacts=${containsAll(progressView, needles.promptContextArtifacts.viewRequired)
      && containsAll(eventBackend, needles.promptContextArtifacts.backendRequired)}`,
    `lazyArtifactPreview=${containsAll(progressView, needles.lazyArtifactPreview.progressRequired)
      && containsAll(commandViewer, needles.lazyArtifactPreview.commandViewerRequired)
      && containsAll(uiSource, needles.lazyArtifactPreview.uiRequired)
      && containsAll(dashboardServer, needles.lazyArtifactPreview.serverRequired)}`,
    `noViewControllerCycles=${viewRenderers.every(source =>
      containsNone(source, needles.noViewControllerCycles.forbidden))}`,
    `lazyReviewExpansion=${containsAll(reviewState, needles.lazyReviewExpansion.stateRequired)
      && containsAll(reviewTypes, needles.lazyReviewExpansion.typesRequired)
      && containsAll(reviewView, needles.lazyReviewExpansion.viewRequired)
      && containsAll(dashboardServer, needles.lazyReviewExpansion.serverRequired)}`,
    `sharedVirtualDiffRows=${containsAll(diffSource, needles.sharedVirtualDiffRows.diffRequired)
      && containsAll(changesView, needles.sharedVirtualDiffRows.changesRequired)
      && containsAll(reviewView, needles.sharedVirtualDiffRows.reviewRequired)
      && containsAll(evidenceView, needles.sharedVirtualDiffRows.evidenceRequired)
      && containsAll(virtualRows, needles.sharedVirtualDiffRows.virtualRowsRequired)
      && containsAll(controller, needles.sharedVirtualDiffRows.controllerRequired)}`,
    `noPerformanceCollection=${containsNone(healthView, needles.noPerformanceCollection.healthForbidden)
      && containsNone(dashboardReviewBackend, needles.noPerformanceCollection.backendForbidden)
      && containsNone(dashboardServer, needles.noPerformanceCollection.serverForbidden)}`,
    `fastWorkspaceCatalog=${workspaceFastPathMarkersValid
      && workspaceFastPath.length > 0
      && workspaceCatalogMarkersValid
      && workspaceCatalogPath.length > 0
      && containsAll(workspaceFastPath, needles.fastWorkspaceCatalog.fastPathRequired)
      && containsNone(workspaceFastPath, needles.fastWorkspaceCatalog.fastPathForbidden)
      && containsNone(workspaceCatalogPath, needles.fastWorkspaceCatalog.catalogForbidden)
      && containsAll(transformService, needles.fastWorkspaceCatalog.serviceRequired)}`,
    `genericBatchedEvidence=${containsAll(evidenceDetail, needles.genericBatchedEvidence.required)}`,
    ...forbidden.map(value => `forbidden:${value}=${controller.includes(value) || stateSource.includes(value) ? "present" : "absent"}`),
  ].join("\n");
}

/** Runs an explicit diff evidence line chip test case. */
function runDiffEvidenceLineChipsCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<{ line: any; items: any[] }>(input, "pattern rail");
  const items = authored.items.map(item => ({
    ...item,
    locations: (item.locations ?? []).map((location: any) => ({
      ...location,
      anchors: diffEvidenceLocationAnchors(location),
    })),
  }));
  const groups = diffEvidenceLineChipGroups(items, authored.line);
  if (!groups.length) return "<empty>";
  return groups.map(group => [
    group.label,
    `tone=${group.tone}`,
    `count=${group.count}`,
    `title=${group.title || "<none>"}`,
    `tooltip=${diffEvidenceMarkerTooltip(group)}`,
  ].join(" ")).join("\n");
}

/** Verifies compact Changes pattern instances project exact rail statuses and reasons. */
function runChangesPatternIndexCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<any>(input, "changes index evidence");
  const previousWorkspace = state.selectedWorkspaceId;
  const previousTransform = state.selectedTransformId;
  const previousContext = state.diffEvidenceContext;
  try {
    state.selectedWorkspaceId = authored.workspace;
    state.selectedTransformId = authored.transform;
    state.diffEvidenceContext = null;
    const context = diffEvidenceContext(authored.file, null);
    const instances = context?.patternItems.flatMap(item =>
      item.locations.map(location =>
        `${location.instanceId}:${location.status}:${location.reason}:${location.anchors.map(anchor =>
          `${anchor.side}:${anchor.startLineNumber}`).join(",") || "<none>"}`)) ?? [];
    const rails = authored.rails.map(line => {
      const groups = diffEvidenceLineChipGroups(context?.patternItems, line);
      return groups.map(group =>
        `${line.kind}:${line.oldLine || line.newLine}:${group.label}|${group.tone}|${diffEvidenceMarkerTooltip(group)}`)
        .join(",");
    });
    return [
      `instances=${instances.join("|")}`,
      `rails=${rails.join(";")}`,
    ].join("\n");
  }
  finally {
    state.selectedWorkspaceId = previousWorkspace;
    state.selectedTransformId = previousTransform;
    state.diffEvidenceContext = previousContext;
  }
}

/** Protects lazy changed-file hydration from dropping compact evidence metadata. */
function runLazyDiffEvidenceMergeCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<any>(input, "diff evidence hydration");
  const compactFile = authored.compactFile ?? {};
  const detail = { file: authored.detailFile ?? {} };
  const previousWorkspace = state.selectedWorkspaceId;
  const previousTransform = state.selectedTransformId;
  const previousContext = state.diffEvidenceContext;
  const previousIssue = state.evidenceIssue;
  try {
    state.selectedWorkspaceId = authored.workspace;
    state.selectedTransformId = authored.transform;
    state.diffEvidenceContext = {
      targetId: authored.targetId,
      patternId: authored.patternId,
    };
    state.evidenceIssue = { targetId: authored.targetId, issueKey: authored.issueKey };
    const merged = mergeChangedFileDetail(compactFile, detail);
    const context = diffEvidenceContext(merged, authored.targetDetail);
    const issueGroups = diffEvidenceLineChipGroups(context?.issueItems, authored.issueRail);
    const patternGroups = diffEvidenceLineChipGroups(context?.patternItems, authored.patternRail);
    return [
      `hydrated=${Boolean(merged.rawPatch)} editRegions=${merged.diffStructure?.editRegions?.length ?? 0}`,
      `compact=patterns:${merged.patternInstances?.length ?? 0} issues:${merged.issueEvidence?.length ?? 0} correlations:${merged.correlations?.length ?? 0}`,
      `summaries=patterns:${context?.patternItems?.length ?? 0} issues:${context?.issueItems?.length ?? 0}`,
      `patternOverlay=${formatEvidenceChipGroups(patternGroups)}`,
      `issueOverlay=${formatEvidenceChipGroups(issueGroups)}`,
      `selected=pattern:${Boolean(context?.patternItems?.[0]?.selected)} issue:${Boolean(context?.issueItems?.[0]?.selected)}`,
      `routes=pattern:${context?.patternItems?.[0]?.href?.startsWith("#evidence?") ?? false} issue:${context?.issueItems?.[0]?.href?.startsWith("#evidence?") ?? false}`,
    ].join("\n");
  }
  finally {
    state.selectedWorkspaceId = previousWorkspace;
    state.selectedTransformId = previousTransform;
    state.diffEvidenceContext = previousContext;
    state.evidenceIssue = previousIssue;
  }
}

/** Formats inline evidence chip groups for stable test output. */
function formatEvidenceChipGroups(groups): string {
  if (!groups?.length) return "<empty>";
  return groups.map(group => `${group.label}|${group.tone}|${group.count}`).join(",");
}

/** Splits one flattened relevant-diff stream at explicit omission rows. */
function splitRelevantDiffRows(rows: any[]): any[][] {
  const groups: any[][] = [[]];
  for (const row of rows) {
    if (row.kind === "omitted") groups.push([]);
    else groups[groups.length - 1].push(row);
  }
  return groups.filter(group => group.length > 0);
}

/** Protects page-owned Evidence file hydration, routing, and inline-hunk rendering. */
function runLazyEvidenceFileDetailCase(input: DashboardTestInput): string {
  const authored = parseScenarioInput<{
    workspace: string;
    transform: string;
    targetId: string;
    filePath: string;
    connectedFilePath: string;
    locations: any[];
    connectedLocation: any;
    issueKey: string;
    patternId: string;
    firstRoute: string;
    secondRoute: string;
    nestedKey: string;
  }>(input, "evidence file script");
  const previousWorkspace = state.selectedWorkspaceId;
  const previousTransform = state.selectedTransformId;
  const previousActivePage = state.activePage;
  const previousEvidenceState = {
    evidenceSelectionKind: state.evidenceSelectionKind,
    evidencePattern: state.evidencePattern,
    evidenceIssue: state.evidenceIssue,
    evidenceValidation: state.evidenceValidation,
    evidenceSelectedItemKey: state.evidenceSelectedItemKey,
    evidenceStatusFilter: state.evidenceStatusFilter,
    evidenceTypeFilter: state.evidenceTypeFilter,
    evidenceTargetFilter: state.evidenceTargetFilter,
    evidenceSearch: state.evidenceSearch,
  };
  let evidenceResource = null;
  try {
    state.selectedWorkspaceId = authored.workspace;
    state.selectedTransformId = authored.transform;
    const targetId = authored.targetId;
    const filePath = authored.filePath;
    const issueSlot = evidenceChangedFileDetailSlot(targetId, filePath);
    const patternSlot = evidenceChangedFileDetailSlot(targetId, filePath);
    const file = mergeChangedFileDetail(
      { targetId, filePath },
      {
        file: {
          targetId,
          filePath,
          rawPatch: requireScenarioInput(input, "patch evidence file").text
            .replace("\n <blank-context>\n", "\n \n"),
        },
      });
    const locations = authored.locations;
    const row = {
      file,
      locationDetails: new Map(locations.map((location, index) => [`issue-${index}`, location])),
    };
    const connectedFile = mergeChangedFileDetail(
      { targetId, filePath: authored.connectedFilePath },
      {
        file: {
          targetId,
          filePath: authored.connectedFilePath,
          rawPatch: requireScenarioInput(input, "patch connected file").text,
        },
      });
    const connectedLocation = authored.connectedLocation;
    const connectedRows = evidenceLocationsRelevantDiffRows(
      { file: connectedFile },
      [connectedLocation]);
    const connectedHunks = splitRelevantDiffRows(connectedRows);
    const relevantRows = evidenceLocationsRelevantDiffRows(row, [locations[0]]);
    const hunks = splitRelevantDiffRows(relevantRows);
    const flattenedRows = evidenceLocationsRelevantDiffRows(row, locations);
    const flattenedRegions = [[]];
    for (const flattenedRow of flattenedRows) {
      if (flattenedRow.kind === "omitted") {
        flattenedRegions.push([]);
      }
      else if (flattenedRow.kind === "added" || flattenedRow.kind === "removed") {
        flattenedRegions[flattenedRegions.length - 1].push(flattenedRow);
      }
    }
    const issueRoute = evidenceEntryApiPath("issue", authored.issueKey, "batch=1");
    const patternRoute = evidenceEntryApiPath("pattern", authored.patternId, "batch=1");
    const fileRoute = evidenceChangedFileApiPath(targetId, filePath);
    const rows = hunks.flat();
    const omissionRows = flattenedRows.filter(row => row.kind === "omitted");
    evidenceResource = createPageResource("evidence", createFilters(undefined));
    state.activePage = evidenceResource;
    applyEvidenceRouteParams(new URLSearchParams(authored.firstRoute));
    const nestedKey = authored.nestedKey;
    activePageSession().expandedEvidenceDetailKeys.add(nestedKey);
    applyEvidenceRouteParams(new URLSearchParams(authored.secondRoute));
    const nestedExpansionPreserved =
      activePageSession().expandedEvidenceDetailKeys.has(nestedKey);
    return [
      `deduplicated=${issueSlot === patternSlot} slot=${issueSlot.replace("\u001f", "|")}`,
      `routes=issue:${issueRoute.includes(`evidence/issue/${authored.issueKey}`) && issueRoute.includes("batch=1")} pattern:${patternRoute.includes(`evidence/pattern/${authored.patternId}`) && patternRoute.includes("batch=1")} file:${fileRoute.includes(`changes/files/${authored.targetId}`)}`,
      `inlineHunks=${hunks.length} changedRows=${rows.filter(row => row.kind === "added" || row.kind === "removed").length} contextRows=${rows.filter(row => row.kind === "context").length}`,
      `connectedHunks=${connectedHunks.length} changedRows=${connectedRows.filter(row => row.kind === "added" || row.kind === "removed").length} contextRows=${connectedRows.filter(row => row.kind === "context").length} sharedContext=${connectedRows.filter(row => row.text === "shared").length}`,
      `flattenedChangedRows=${flattenedRows.filter(row => row.kind === "added" || row.kind === "removed").length} contextRows=${flattenedRows.filter(row => row.kind === "context").length} omittedRows=${omissionRows.length}`,
      `changedRegions=${flattenedRegions.map(region => region.length).join(",")} omission=${omissionRows[0]?.text ?? "<none>"} gutter=${omissionRows[0]?.oldLine ?? "<none>"}/${omissionRows[0]?.newLine ?? "<none>"}`,
      `nestedExpansionPreserved=${nestedExpansionPreserved}`,
      `bounded=${!flattenedRows.some(row => row.text?.includes("unrelated")) && !flattenedRows.some(row => row.kind === "context" && !row.text?.trim())}`,
      `patchHydrated=${Boolean(file.rawPatch)}`,
    ].join("\n");
  }
  finally {
    evidenceResource?.dispose();
    state.selectedWorkspaceId = previousWorkspace;
    state.selectedTransformId = previousTransform;
    state.activePage = previousActivePage;
    Object.assign(state, previousEvidenceState);
  }
}

/** Protects contract execution-name ordering and discoverability projection. */
function runContractExecutionDiscoveryCase(input: DashboardTestInput): string {
  const entries = contractExecutionEntries(input.items, input.snapshot?.resources);
  return entries.map(entry =>
    `${entry.name}:${entry.discoverable === undefined ? "unknown" : entry.discoverable ? "available" : "unavailable"}`)
    .join("\n");
}

/** Protects content-driven visibility for optional Contract sections. */
function runContractSectionVisibilityCase(input: DashboardTestInput): string {
  return (input.items ?? []).map(item => {
    const visibility = contractOptionalSectionVisibility(item.contract ?? {});
    return `${item.label}:${Object.entries(visibility)
      .filter(([, visible]) => visible)
      .map(([name]) => name)
      .join(",") || "none"}`;
  }).join("\n");
}

/** Runs a backend status presentation test case. */
function runStatusPresentationCase(input: DashboardTestInput): string {
  return (input.items ?? []).map(item => [
    item.label ?? "case",
    `title=${statusPresentationTitle(item.statusPresentation)}`,
    `tone=${statusPresentationTone(item.statusPresentation)}`,
  ].join(" ")).join("\n");
}

/** Runs a progress target count badge test case. */
function runProgressTargetBadgeCase(input: DashboardTestInput): string {
  return (input.items ?? []).map(item => {
    const badges = progressTargetBadges((item.snapshot ?? null) as any);
    const summary = badges.map(badge => `${badge.filter}:${badge.tone}:${badge.text}`).join(" | ");
    const workbench = progressWorkbenchHasContent(
      Number(item.eventCount ?? 0),
      Number(item.snapshot?.targetCount ?? 0))
      ? "visible"
      : "hidden";
    return `${item.label ?? "case"}: ${summary || "hidden"}; workbench=${workbench}`;
  }).join("\n");
}

/** Formats filter state. */
function formatFilters(filters: EventFilterState): string {
  return [
    `target=${filters.eventTargetFilter}`,
    `category=${filters.eventCategoryFilter}`,
    `severity=${filters.eventSeverityFilter}`,
    `kind=${filters.eventKindFilter}`,
    `show=${filters.eventWindowLimit}`,
    `page=${filters.eventPageIndex}`,
    `search=${filters.eventSearch || "<empty>"}`,
  ].join(" ");
}

/** Formats route state. */
function formatRouteState(routeState: ReturnType<typeof eventRouteStateFromParams>): string {
  return [
    formatFilters(routeState),
    `event=${routeState.eventSequenceFilter ?? "<none>"}`,
    `selected=${routeState.selectedEventSequence ?? "<none>"}`,
    `scroll=${routeState.scrollToEventSequence ?? "<none>"}`,
    `expanded=${[...routeState.expandedEventSequences].sort((left, right) => left - right).join(",") || "<none>"}`,
  ].join("\n");
}

/** Runs the authored compact evidence catalog through supported source projection. */
function runEvidenceLedgerSourcesCase(input: DashboardTestInput): string {
  const snapshot = parseScenarioInput<LooseRecord>(input, "evidence catalog");
  return formatEvidenceSources(evidenceLedgerSources(snapshot));
}

/** Verifies instance statuses, rail reasons, filters, and correlated diff-shape disclosure hierarchy. */
function runPatternEvidencePresentationCase(input: DashboardTestInput): string {
  const instances = parseScenarioInput<any[]>(input, "pattern instances");
  const rail = parseScenarioInput<{ line: any; items: any[] }>(input, "pattern rail");
  const shapeInput = parseScenarioInput<any>(input, "pattern locations");
  const rows = instances.map(instance => ({
    ...instance,
    statuses: new Set([instance.status]),
    locations: new Map(),
  }));
  const statusOptions = evidenceExpectedPatternLocationStatusOptions
    .filter(([status]) => status !== "all")
    .map(([status]) => status);
  const filtered = statusOptions.map(status =>
    `${status}:${rows.filter(row => evidencePatternRowStatus(row) === status)
      .map(row => row.instanceId).join(",") || "<none>"}`);
  const normalizedRail = rail.items.map(item => ({
    ...item,
    locations: (item.locations ?? []).map(location => ({
      ...location,
      anchors: diffEvidenceLocationAnchors(location),
    })),
  }));
  const railGroup = diffEvidenceLineChipGroups(normalizedRail, rail.line)[0];
  const previousDocument = globalThis.document;
  let shapeTree = "<none>";
  let filePresentation = "<none>";
  try {
    globalThis.document = createDashboardDocumentShim();
    const fileRows = evidencePatternFileRows(
      shapeInput.pattern,
      shapeInput.snapshot ?? {},
      shapeInput.targetDetail);
    const row = fileRows[0];
    const locationView = evidencePatternLocationView(row, "pattern-view");
    const disclosure = findDashboardElements(
      locationView,
      "evidence-pattern-code-shapes")[0];
    const viewers = findDashboardElements(
      locationView,
      "evidence-location-leaf");
    const statuses = findDashboardElements(
      locationView,
      "dashboard-leaf-badge");
    const titles = findDashboardElements(
      locationView,
      "dashboard-leaf-strip-title");
    shapeTree = disclosure ? formatDashboardElementTree(disclosure) : "<none>";
    filePresentation = [
      `rows=${fileRows.length}`,
      `matches=${row.matchCount}`,
      `viewers=${viewers.length}`,
      `statuses=${statuses.map(status => status.textContent).join(",")}`,
      `titles=${titles.map(title => formatDashboardElementTree(title)).join("|") || "<none>"}`,
      `reasonBlocks=${findDashboardElements(locationView, "evidence-pattern-location-review").length}`,
    ].join(" ");
  }
  finally {
    if (previousDocument) globalThis.document = previousDocument;
    else delete (globalThis as any).document;
  }
  return [
    `instances=${instances.map(instance => `${instance.instanceId}:${instance.status}:${instance.reason}`).join("|")}`,
    `expectedFilters=${statusOptions.join(",")}`,
    `forbiddenFilters=${evidenceForbiddenPatternLocationStatusOptions.filter(([status]) => status !== "all").map(([status]) => status).join(",")}`,
    `filtered=${filtered.join("|")}`,
    `rail=${railGroup ? diffEvidenceMarkerTooltip(railGroup) : "<none>"}`,
    `filePresentation=${filePresentation}`,
    `diffShapes=${shapeTree}`,
  ].join("\n");
}

/** Formats evidence ledger source rows. */
function formatEvidenceSources(sources: ReturnType<typeof evidenceLedgerSources>): string {
  if (!sources.length) return "<empty>";
  return sources.map(source => {
    const id = source.type === "validation"
      ? source.item.validationId ?? source.item.command ?? "<none>"
      : source.type === "issue"
        ? `${source.item.issueGroupKey ?? source.item.code ?? source.item.issueId ?? "<none>"}:${source.item.status ?? "<none>"}:${source.item.issueLocationCount ?? 1}`
      : source.item.patternId ?? source.item.title ?? "<none>";
    if (source.type !== "pattern") {
      return `${source.type}:${source.item.targetId ?? "all"}:${id}`;
    }
    const item = evidencePatternItem(source.item);
    return `pattern:${source.item.targetId ?? "all"}:${id}:matches=${item.meta}:tone=${item.tone}:verdict=${item.status || "<none>"}`;
  }).join("\n");
}

/** Formats event dropdown layout. */
function formatDropdownLayout(layout: ReturnType<typeof selectDropdownLayout>): string {
  return [
    `left=${layout.left}`,
    `width=${layout.width}`,
    `minWidth=${layout.minWidth}`,
    `maxWidth=${layout.maxWidth}`,
  ].join("\n");
}

/** Formats an event list for stable test output. */
function formatEvents(events: TransformEvent[]): string {
  if (!events.length) return "<empty>";
  return events.map(event => `${event.sequence ?? "?"}:${event.severity ?? "<none>"}:${event.kind ?? "<none>"}:${event.summary ?? ""}`).join("\n");
}

/** Formats event tones for stable test output. */
function formatEventTones(events: TransformEvent[]): string {
  if (!events.length) return "<empty>";
  return events.map(event => [
    event.sequence ?? "?",
    event.kind ?? "<none>",
    `filter=${eventKindFilterValue(event)}`,
    `label=${eventDisplayLabel(event)}`,
    `iconName=${eventIcon(event)}`,
    `status=${event.status ?? "<none>"}`,
    `decision=${event.decision ?? "<none>"}`,
    `severityTone=${eventSeverityTone(event)}`,
    `rail=${eventRailTone(event)}`,
    `icon=${eventIconTone(event)}`,
  ].join(" ")).join("\n");
}
