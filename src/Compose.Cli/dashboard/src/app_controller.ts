////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      app_controller.ts
//
//  Abstract:
//      Shell, lifecycle, route, visibility, SSE, and active-resource orchestration.
//

import { DashboardApiError,dashboardBackendAvailabilityEventName,dashboardBackendUnavailableEventName,deleteJson,getJson,postActionJson,scopedApiPath } from "./infrastructure/api";
import { dashboardPreferencesStatusEventName,flushPendingDashboardPreferences,hasPendingDashboardPreferences,loadDashboardUserPreferences } from "./infrastructure/preferences";
import {
dashboardHealthRefreshDelayMilliseconds,
defaultDashboardView,
defaultTargetPageSize,
views
} from "./constants";
import {
abortDashboardWork,
dashboardInvalidationPlan,
pauseDashboardWork,
shouldAcceptDashboardInvalidation,
shouldAcceptReviewDecisionInvalidation,
shouldRefreshCatalogOnVisibility,
transformIterationRunning,
} from "./infrastructure/lifecycle";
import { disposeDomTree,el } from "./ui/dom";
import {
formatClock,
formatShortDate,
norm,
shortId,
titleLabel
} from "./ui/format";
import { icon,renderStaticIcons } from "./ui/icons";
import { installOverlayScrollbars,overlayScrollIsUserDriven } from "./ui/scrollbars";
import { PageResource } from "./infrastructure/page_resource";
import { SequencedResource,validateResourceSequence } from "./infrastructure/sequenced_resource";
import { statusPresentationTone,toneClass } from "./ui/presentation";
import { parseHashRoute,progressRoute,syncCurrentRoute } from "./routes";
import { applyDashboardTheme, preferredDashboardTheme, resolveDashboardTheme } from "./ui/theme";
import { acknowledgeDashboardReview,applyDashboardNavigationAttention,applyDashboardNavigationLayout,reviewAttentionStoragePrefix } from "./ui/navigation_layout";
import {
dashboardContextOptions,
dashboardContextValue,
gitRemoteDisplayInfo,
isUnavailableTransform,
} from "./shell_context";
import type { DashboardContextOption } from "./shell_context";
import { activePageSession,state } from "./state";
import { canvasRestartMessage, type CanvasRuntimeSnapshot } from "../shared/runtime_types";
import { dashboardNavigationView,dashboardVisibleViews,isGlobalDashboardView } from "./state/navigation";
import {
clearCurrentTransformResourceCache,
invalidateCurrentTransformResourceCache,
resetCurrentTransformResourceCache,
warmCurrentTransformResourceCache
} from "./infrastructure/cache";
import type {
DashboardView,
DashboardRuntimeHealth,
LooseRecord,
TransformContractResponse,
TransformDashboardChanges,
TransformDashboardEventPage,
TransformEvidenceCatalog,
TransformDashboardInvalidation,
TransformStatusSnapshot
} from "./types";
import {
confirmDashboardAction,
createDashboardEditorDialog,
dashboardOverlayMessage,
dashboardSelectionCheck,
inlineDetailContainerThreshold,
inlineDetailMediaQuery,
installDashboardPanelHeadCollapse,
installInfoTooltips,
installResponsiveControlBars,
hideDashboardTooltip,
refreshInlineDetailLayoutClass,
showDashboardActionError,
showDashboardDialog,
showOverflowTooltip,
setInlineDetailContainerMatch
} from "./ui/dashboard";
import { bindActivePageControls,createPageResource,resetDashboardPanel,setDashboardFilter } from "./views";
import { activeChangesModel,applyDiffRouteParams,renderDiff,renderDiffSummaryPills,resetDiffSplit } from "./views/changes";
import { contractEditEventName,contractRunEventName,renderContract,renderContractActions } from "./views/contract";
import { reviewContractCreatedEventName,showTransformContractDialog } from "./views/review_contract";
import { showReviewStartDialog } from "./views/review_start";
import { createDashboardHome } from "./views/home";
import { showDashboardSettingsDialog } from "./views/settings";
import { showIterationConfigurationDialog } from "./views/review_iteration";
import { activeEventInsights,activeEventPage,applyEventRouteParams,loadProgressSupplementalResources,pauseProgressSupplementalRefreshes,refreshProgressEventInsights,renderCachedProgressResources,renderEvents,renderProgress,renderProgressActions,renderProgressSupplementalAvailability,resetProgressSupplementalRefreshes,resumeProgressSupplementalRefreshes } from "./views/progress";
import type { ProgressPageResource } from "./views/progress";
import {
applyTargetRouteParams,
reloadProgressTargetResources,
warmProgressTargetPage
} from "./views/progress_targets";
import { applyEvidenceRouteParams,closeEvidenceSelection,disposeEvidenceContinuations,renderEvidence } from "./views/evidence";
import { dashboardHomeHealthStatus,healthComposeCliRestartEventName,healthDatabaseRebuildEventName,renderHealth } from "./views/health";
import {
  captureReviewNavigationSnapshot,
  disposeReviewBulkViewport,
  renderReview,
  resumeReviewBulkViewport,
  restoreReviewNavigationSnapshot,
  stopReviewBulkViewport,
  type ReviewNavigationSnapshot,
  type ReviewPage
} from "./views/review";
import { updateContractLayout } from "./views/layout";
import { clearDashboardPageAvailability,activePageData,activePageModel,closeSelectDropdowns,dashboardDropdownInternalScrollUntil,dashboardLoadFallbackMessage,div,handleSelectDropdownMenuScroll,handleSelectDropdownMenuWheel,lowerInitialLabel,openSelectDropdown,renderDashboardPageAvailability,renderDashboardPanelAvailability,renderUnavailableDashboardControls } from "./views/view_shared";

/** In-flight workspace catalog request owned by the visible document. */
let catalogRequest: AbortController | null = null;

/** Shared catalog refresh promise used to coalesce concurrent lifecycle requests. */
let catalogRefresh: Promise<void> | null = null;

/** In-flight transform-independent health request owned by the shell. */
let dashboardHealthRequest: AbortController | null = null;

/** Visible-document timer that refreshes transform-independent health. */
let dashboardHealthRefreshTimer: number | null = null;

/** One reconstructable parent page in the contextual subpage stack. */
interface DashboardNavigationFrame {
  /** Parent dashboard view. */
  view: DashboardView;

  /** Workspace selected by the parent view. */
  workspaceId: string | null;

  /** Transform selected by the parent view. */
  transformId: string | null;

  /** Optional reconstructable parent state. */
  snapshot?: ReviewNavigationSnapshot;
}

/** Optional behavior for one active-page load and render. */
interface ActivePageLoadOptions {
  /** Whether to replace the current page owner before loading. */
  replaceResource?: boolean;

  /** Whether to preserve focused text-control state. */
  preserveFocus?: boolean;
}

/** Behavior toggles for switching the active transform selection. */
interface TransformSelectionOptions {
  updateHistory?: boolean;
  route?: ReturnType<typeof parseHashRoute>;
}

/** Focus and selection state restored after an automatic text-control rerender. */
interface DashboardTextFocus {
  /** Focused control identifier. */
  id: string;

  /** Selection start offset. */
  start: number | null;

  /** Selection end offset. */
  end: number | null;

  /** Selection direction. */
  direction: "forward" | "backward" | "none" | null;

  /** Horizontal control scroll offset. */
  scrollLeft: number;

  /** Vertical control scroll offset. */
  scrollTop: number;
}

/** Contextual parents retained as lightweight UI snapshots, never live page resources. */
const contextualNavigationStack: DashboardNavigationFrame[] = [];

/** Frame waiting to restore after its parent page resource reloads. */
let pendingNavigationRestore: DashboardNavigationFrame | null = null;

/** Initial delay used to coalesce resource invalidations. */
const resourceRefreshDelayMilliseconds = 250;

/** Maximum retry delay for a resource that remains stale after loading. */
const maximumResourceRefreshDelayMilliseconds = 5000;

/** Active invalidation stream for the selected transform. */
let invalidationStream: EventSource | null = null;

/** Debounce and retry timer for stale sequenced resources. */
let resourceRefreshTimer: number | null = null;

/** Delay for the next failed-resource retry. */
let resourceRefreshRetryDelayMilliseconds = resourceRefreshDelayMilliseconds;
/** Newest target sequence waiting for an Events reload to finish first. */
let pendingProgressTargetSequence: number | null = null;

/** Catalog load failure retained until a successful refresh. */
let catalogLoadError: string | null = null;
const initialTransformPresence = document.body.dataset.dashboardHasTransforms;
let catalogInitialized = false;

/** Page failures remain visible until that page loads successfully or selection changes. */
const navigationPageErrors = new Map<DashboardView, string>();
/** Whether transform status is unavailable for tab visibility decisions. */
let navigationStatusUnavailable = false;

/** Initial markup retained so active views can be restored after route changes. */
const viewTemplates = new Map([...document.querySelectorAll<HTMLElement>(".view")]
  .map(section => [section.id, section.innerHTML]));

let homePage: ReturnType<typeof createDashboardHome> | null = null;
let lastHandledRouteUrl: string | null = null;
let contextPickerDialog: HTMLDialogElement | null = null;
let contextPickerOpening = false;
const canvasDashboard = document.body.dataset.dashboardCanvas === "true";
if (canvasDashboard) state.backendUnavailableReason = "Connecting to the Compose backend.";
let canvasConnecting = canvasDashboard;
let canvasConnectionRefresh: Promise<void> | null = null;
let completeCanvasStartup: (() => Promise<void>) | null = null;
const pendingShellActions = new Set<string>();

interface CanvasBackendConnection {
  state: "connecting" | "ready" | "unavailable";
  error: { code: string; message: string; cliVersion?: string } | null;
  runtime?: CanvasRuntimeSnapshot;
}
let runtimeRestartDialogPending = false;
let canvasRuntimeRevision = 0;

async function postCanvasRuntimeAction(path: string, action: string, body?: object): Promise<void> {
  const revision = canvasRuntimeRevision;
  const result = await postActionJson<CanvasBackendConnection>(path, action, body);
  if (canvasRuntimeRevision !== revision) return;
  state.canvasRuntime = result.runtime ?? null;
  renderBackendAvailability();
}

async function restartCanvasRuntime(): Promise<void> {
  if (!canvasDashboard || runtimeRestartDialogPending
    || !state.canvasRuntime?.restartReason || state.canvasRuntime.inFlight) return;
  runtimeRestartDialogPending = true;
  try {
    const force = state.canvasRuntime.restartReason === "active";
    if (force) {
      const confirmed = await confirmDashboardAction({
        title: "Force restart the Compose backend?",
        detail: "This interrupts all running transforms. Unfinished work may need recovery and will not resume automatically.",
        iconName: "restart",
        tone: "warning",
        variant: "divided",
        confirmLabel: "Force restart",
        confirmValue: "force-restart",
        canConfirm: () => state.canvasRuntime?.restartReason === "active" && !state.canvasRuntime.inFlight,
        confirmDisabledReason: () => "The backend state changed; close this dialog and retry",
      });
      if (!confirmed) return;
    }
    await postCanvasRuntimeAction("/api/canvas/restart", force ? "force-restart-compose-runtime" : "restart-compose-runtime",
      force ? { force: true } : undefined);
  }
  catch (error) {
    showDashboardActionError("Couldn't restart Compose backend",
      dashboardActionErrorMessage(error, "Compose backend could not be restarted.", true));
  }
  finally { runtimeRestartDialogPending = false; }
}

/** Applies connection gates without replacing open forms or accepted page data. */
function renderBackendAvailability(): void {
  const healthStatus = dashboardHomeHealthStatus(Boolean(state.backendUnavailableReason && !canvasConnecting), catalogLoadError);
  const blockingError = healthStatus?.blocking ? healthStatus.message : null;
  const connectionReason = state.backendUnavailableReason
    ?? (completeCanvasStartup ? "Loading dashboard data." : null);
  const reason = connectionReason ?? blockingError;
  homePage?.setBackendAvailable(!reason, canvasConnecting || Boolean(completeCanvasStartup && !blockingError));
  homePage?.setHealthStatus(healthStatus);
  homePage?.setRuntimeStatus(canvasDashboard && state.backendUnavailableReason ? state.canvasRuntime : null);
  for (const id of ["dashboard-create-transform", "dashboard-start-review", "dashboard-settings"]) {
    const button = document.getElementById(id);
    if (button instanceof HTMLButtonElement) button.disabled = (id !== "dashboard-settings" && Boolean(reason)) || pendingShellActions.has(id);
  }
  const selector = document.querySelector<HTMLButtonElement>("#dashboard-context-select > button");
  if (selector) selector.disabled = Boolean(reason) || !hasKnownDashboardTransforms() || Boolean(catalogLoadError);
  for (const view of views) {
    if (view === "home" || view === "health") continue;
    const section = document.getElementById(`view-${view}`);
    if (section) section.inert = Boolean(connectionReason);
  }
  document.dispatchEvent(new Event(dashboardBackendAvailabilityEventName));
}

/** Uses existing Health and page availability surfaces for canvas connection state. */
function applyCanvasConnection(connection: CanvasBackendConnection): void {
  const wasAvailable = state.backendUnavailableReason === null;
  canvasConnecting = connection.state === "connecting";
  state.backendUnavailableReason = connection.state === "ready"
    ? null : connection.error?.message || "Connecting to the Compose backend.";
  state.backendUnavailableCode = connection.state === "unavailable"
    ? connection.error?.code ?? "compose_backend_unavailable" : null;
  state.backendCliVersion = connection.error?.cliVersion ?? null;
  if (connection.runtime) state.canvasRuntime = connection.runtime;
  if (wasAvailable && state.backendUnavailableReason) {
    pauseTransformLifecycle();
    dashboardHealthRequest?.abort();
  }
  renderBackendAvailability();
  if (!state.backendUnavailableReason) {
    if (!wasAvailable) setConnection("connected", "success");
    return;
  }
  setConnection(canvasConnecting ? "connecting" : "disconnected", canvasConnecting ? "info" : "error");
  if (state.currentView === "health" || (state.currentView !== "home" && !activePageModel())) {
    renderActivePageAvailability(canvasConnecting ? "loading" : "error", state.backendUnavailableReason);
  }
}

/** Reuses the Health refresh cycle; a pending connect completes without another timer. */
async function refreshCanvasConnection(retry = false, recovered = false): Promise<void> {
  if (canvasConnectionRefresh) return canvasConnectionRefresh;
  const refresh = (async () => {
    try {
      const recovering = recovered || state.backendUnavailableReason !== null;
      if (retry && state.backendUnavailableReason && !canvasConnecting) {
        applyCanvasConnection(await postActionJson<CanvasBackendConnection>(
          "/api/canvas/reconnect", "reconnect-dashboard"));
      }
      const connection = await getJson<CanvasBackendConnection>("/api/canvas/connection");
      applyCanvasConnection(connection);
      if (connection.state !== "ready") return;
      if (completeCanvasStartup) {
        await completeCanvasStartup();
        completeCanvasStartup = null;
        renderDashboardSelection();
      }
      else if (recovering) {
        await refreshWorkspaceList();
        await loadDashboardUserPreferences();
        if (state.currentView !== "health") await loadDashboardHealth();
        await resumePausedTransformLifecycle();
      }
      else if (state.preferenceError && !hasPendingDashboardPreferences()) {
        await loadDashboardUserPreferences();
      }
      await flushPendingDashboardPreferences();
    }
    catch (error) {
      console.warn("Failed to connect the Compose dashboard.", error);
      applyCanvasConnection({
        state: "unavailable",
        error: { code: "compose_backend_unavailable", message: dashboardActionErrorMessage(error, dashboardLoadFallbackMessage) },
      });
    }
  })();
  canvasConnectionRefresh = refresh;
  try { await refresh; }
  finally { if (canvasConnectionRefresh === refresh) canvasConnectionRefresh = null; }
}

/** Loads the catalog at explicit lifecycle boundaries only. */
async function refreshWorkspaceList(force = false): Promise<void> {
  if (state.backendUnavailableReason) return;
  if (catalogRefresh) {
    if (!force) return catalogRefresh;
    const activeRefresh = catalogRefresh;
    await activeRefresh;
    if (catalogRefresh && catalogRefresh !== activeRefresh) return catalogRefresh;
  }
  const refresh = (async () => {
    const controller = new AbortController();
    catalogRequest = controller;
    try {
      const result = await getJson<{ workspaces: typeof state.workspaces }>("/api/workspaces", controller.signal);
      if (catalogRequest !== controller) return;
      state.workspaces = Array.isArray(result.workspaces) ? result.workspaces : [];
      catalogLoadError = null;
      catalogInitialized = true;
      renderDashboardSelection();
      renderSidebarHealth(state.connectionTone, state.connectionLabel);
    }
    catch (error) {
      if (!PageResource.isCancellation(error) && !state.backendUnavailableReason) {
        console.warn("Failed to refresh dashboard catalog.", error);
        catalogLoadError = dashboardLoadFallbackMessage;
        renderDashboardSelection();
        renderSidebarHealth(state.connectionTone, state.connectionLabel);
      }
    }
    finally {
      if (catalogRequest === controller) catalogRequest = null;
    }
  })();
  catalogRefresh = refresh;
  try {
    await refresh;
  }
  finally {
    if (catalogRefresh === refresh) catalogRefresh = null;
  }
}

/** Refreshes transform-independent health used by the sidebar outside the Health page. */
async function loadDashboardHealth(): Promise<void> {
  if (state.backendUnavailableReason) return;
  dashboardHealthRequest?.abort();
  const controller = new AbortController();
  dashboardHealthRequest = controller;
  try {
    const health = await getJson<DashboardRuntimeHealth>("/api/dashboard-health", controller.signal);
    if (dashboardHealthRequest !== controller) return;
    state.dashboardHealth = health;
    state.dashboardHealthError = null;
    renderBackendAvailability();
    renderSidebarHealth(state.connectionTone, state.connectionLabel);
  } catch (error) {
    if (!PageResource.isCancellation(error) && !state.backendUnavailableReason) {
      state.dashboardHealthError = dashboardActionErrorMessage(error, dashboardLoadFallbackMessage);
      renderBackendAvailability();
      renderSidebarHealth("error", "disconnected");
      console.warn("Failed to load dashboard health.", error);
    }
  } finally {
    if (dashboardHealthRequest === controller) dashboardHealthRequest = null;
  }
}

/** Reports whether the loaded catalog already contains any transform. */
function hasKnownDashboardTransforms(): boolean {
  if (!catalogInitialized) return initialTransformPresence === "true";
  return state.workspaces.some(workspace =>
    Array.isArray(workspace.transforms) && workspace.transforms.length > 0);
}

/** Refreshes global Health through its active page owner or the shared sidebar request. */
async function refreshDashboardHealth(recovered = false): Promise<void> {
  if (document.visibilityState !== "visible") return;
  if (canvasDashboard) {
    await refreshCanvasConnection(true, recovered);
    if (state.backendUnavailableReason) return;
  }
  const healthRefresh = state.currentView === "health"
    ? loadActivePage(0, {
      preserveFocus: true,
    })
    : loadDashboardHealth();
  await Promise.all([
    healthRefresh,
    hasKnownDashboardTransforms() && !catalogLoadError
      ? Promise.resolve()
      : refreshWorkspaceList(),
  ]);
}

/** Schedules the next global Health refresh after the prior request has completed. */
function scheduleDashboardHealthRefresh(): void {
  if (dashboardHealthRefreshTimer !== null || document.visibilityState !== "visible") return;
  dashboardHealthRefreshTimer = window.setTimeout(async () => {
    dashboardHealthRefreshTimer = null;
    try {
      await refreshDashboardHealth();
    }
    finally {
      scheduleDashboardHealthRefresh();
    }
  }, dashboardHealthRefreshDelayMilliseconds);
}

/** Stops scheduled global Health refreshes while the document is hidden. */
function stopDashboardHealthRefresh(): void {
  if (dashboardHealthRefreshTimer !== null) window.clearTimeout(dashboardHealthRefreshTimer);
  dashboardHealthRefreshTimer = null;
  dashboardHealthRequest?.abort();
  dashboardHealthRequest = null;
}

/** Resolves the explicitly requested workspace or transform without selecting a default. */
function pickWorkspace(requestedId, requestedTransformId) {
  if (requestedId) {
    return state.workspaces.find(item => item.workspace?.workspaceId === requestedId) ?? null;
  }
  return requestedTransformId
    ? state.workspaces.find(item => pickTransform(item, requestedTransformId)) ?? null
    : null;
}

/** Resolves only the transform explicitly identified by its id or name. */
function pickTransform(workspace, requestedId) {
  const transforms = workspace?.transforms ?? [];
  if (!requestedId) return null;
  const normalized = String(requestedId).toLowerCase();
  return transforms.find(item =>
    String(item.id ?? "").toLowerCase() === normalized
    || String(item.name ?? "").toLowerCase() === normalized) ?? null;
}

/** Returns whether a transform summary represents an incompatible saved database. */
function isIncompatibleTransform(transform) {
  return Boolean(transform?.isIncompatible) || norm(transform?.statusPresentation?.state) === "incompatible";
}

/** Restores pristine transform-scoped markup after the selected transform changes. */
function resetActiveTransformView(): void {
  if (isGlobalDashboardView(state.currentView) || state.currentView === "home") return;
  const section = document.getElementById(`view-${state.currentView}`);
  if (!section) return;
  section.innerHTML = viewTemplates.get(section.id) ?? "";
  bindActiveViewControls();
}

/** Disposes all selected-transform state and presentation immediately. */
function resetTransformState(): void {
  const preserveActivePage = isGlobalDashboardView(state.currentView);
  if (state.currentView === "evidence") {
    disposeEvidenceContinuations(state.activePage);
  }
  resetViewState(state.currentView);
  stopTransformLifecycle(preserveActivePage);
  resetProgressSupplementalRefreshes();
  clearContextualNavigation();
  state.selectedTargetId = null;
  state.selectedPatternId = null;
  state.contractPatternSearch = "";
  state.contractPatternRoleFilter = "all";
  state.eventTargetFilter = "all";
  state.reviewTargetFilter = "all";
  state.diffTargetFilter = "all";
  state.lastEventSequence = 0;
  resetActiveTransformView();
}

/** Resets scalar route preferences for a page that is being left. */
function resetViewState(view): void {
  if (view === "progress") {
    resetProgressSupplementalRefreshes();
    state.selectedTargetId = null;
    state.targetFilter = "all";
    state.targetSearch = "";
    state.targetPageSize = defaultTargetPageSize;
    state.targetPageIndex = 1;
    window.clearTimeout(state.targetFilterTimer);
    state.targetFilterTimer = null;
    state.eventSequenceFilter = null;
    state.selectedEventSequence = null;
    state.scrollToEventSequence = null;
    window.clearTimeout(state.eventFilterTimer);
    state.eventFilterTimer = null;
  }
  else if (view === "transform") {
    state.selectedPatternId = null;
    state.contractPatternSearch = "";
    state.contractPatternRoleFilter = "all";
  }
  else if (view === "review") {
    disposeReviewBulkViewport();
    state.reviewSearch = "";
    state.reviewTypeFilter = "all";
    state.reviewTargetFilter = "all";
  }
  else if (view === "evidence") {
    state.evidenceSelectionKind = "ledger";
    state.evidenceSelectedItemKey = null;
    state.evidencePattern = null;
    state.evidenceIssue = null;
    state.evidenceValidation = null;
  }
  else if (view === "diff") {
    state.diffSelectedFile = null;
    state.diffEvidenceContext = null;
  }
}

/** Captures only reconstructable UI state before materializing a contextual subpage. */
function captureNavigationFrame(view: DashboardView): DashboardNavigationFrame {
  const frame: DashboardNavigationFrame = {
    view,
    workspaceId: state.selectedWorkspaceId,
    transformId: state.selectedTransformId,
  };
  if (view === "review" && state.activePage?.key === "review") {
    frame.snapshot = captureReviewNavigationSnapshot(state.activePage);
  }
  return frame;
}

/** Restores one parent frame after its fresh page data has been accepted. */
function restoreNavigationFrame(
  frame: DashboardNavigationFrame,
  resource: NonNullable<typeof state.activePage>): void {
  if (frame.view !== state.currentView
    || frame.workspaceId !== state.selectedWorkspaceId
    || frame.transformId !== state.selectedTransformId) return;
  if (frame.snapshot?.kind === "review") {
    restoreReviewNavigationSnapshot(frame.snapshot, resource);
  }
}

/** Drops contextual navigation frames when their parent journey is abandoned. */
function clearContextualNavigation(): void {
  contextualNavigationStack.length = 0;
  pendingNavigationRestore = null;
}

/** Selects a transform and creates only its active page resource. */
async function selectDashboardTransform(workspaceId, transformId, options: TransformSelectionOptions = {}): Promise<void> {
  const workspace = pickWorkspace(workspaceId, transformId);
  const transform = pickTransform(workspace, transformId);
  const nextWorkspaceId = workspace?.workspace?.workspaceId ?? null;
  const nextTransformId = transform?.id ?? null;
  if (nextWorkspaceId && nextTransformId
      && (isUnavailableTransform(transform) || isIncompatibleTransform(transform))) {
    deselectUnavailableTransform(
      nextWorkspaceId,
      transform,
      options.updateHistory !== false);
    return;
  }
  const changed = nextWorkspaceId !== state.selectedWorkspaceId || nextTransformId !== state.selectedTransformId;
  if (changed) resetTransformState();
  state.selectedWorkspaceId = nextWorkspaceId;
  state.selectedTransformId = nextTransformId;
  if (changed) resetCurrentTransformResourceCache(nextWorkspaceId, nextTransformId);
  renderDashboardSelection();
  if (options.updateHistory !== false) syncCurrentRoute();
  if (options.route) setView(options.route.view, options.route.params, false, false);
  if (!nextWorkspaceId || !nextTransformId) {
    if (isGlobalDashboardView(state.currentView)) {
      if (document.visibilityState === "visible") await loadActivePage();
    }
    else {
      setView("home", new URLSearchParams(), options.updateHistory !== false, false);
    }
    return;
  }
  if (isGlobalDashboardView(state.currentView)) {
    if (!activePageModel() && document.visibilityState === "visible") await loadActivePage();
    return;
  }
  if (state.currentView === "home" && !options.route) {
    setView(defaultDashboardView, new URLSearchParams(), options.updateHistory !== false, false);
  }
  if (changed || !activePageModel()) renderActivePageLoading();
  if (document.visibilityState === "visible") await resumeTransformLifecycle();
}

/** Renders an active-page-only load failure. */
function renderActivePageError(error: unknown): void {
  if (canvasDashboard && state.backendUnavailableReason) {
    applyCanvasConnection({
      state: canvasConnecting ? "connecting" : "unavailable",
      error: {
        code: state.backendUnavailableCode ?? "compose_backend_unavailable",
        message: state.backendUnavailableReason,
        cliVersion: state.backendCliVersion ?? undefined,
      },
    });
    return;
  }
  if (handleSelectedTransformUnavailable(error)) return;
  console.warn("Failed to load dashboard page.", error);
  const detail = error instanceof Error ? error.message.trim() : "";
  const message = !detail || norm(detail) === "load failed" ? dashboardLoadFallbackMessage : detail;
  if (state.currentView === "home") {
    catalogLoadError = message;
    renderDashboardSelection();
    renderSidebarHealth(state.connectionTone, state.connectionLabel);
    return;
  }
  if (state.currentView === "progress" && activeEventInsights()) {
    renderDashboardPanelAvailability("progress", [".event-stream-panel"], [message], "error");
    return;
  }
  renderActivePageAvailability("error", message);
}

/** Clears selections that are confirmed missing or incompatible. */
function handleSelectedTransformUnavailable(error: unknown): boolean {
  if (!(error instanceof DashboardApiError)
      || !state.selectedWorkspaceId
      || !state.selectedTransformId) {
    return false;
  }
  const workspaceId = state.selectedWorkspaceId;
  const transformId = state.selectedTransformId;
  if (error.code === "transform_not_registered") {
    removeTransformFromDashboardContext(workspaceId, transformId);
    clearDashboardTransformSelection(workspaceId);
    void refreshWorkspaceList(true);
    return true;
  }
  const unavailable = error.code === "unavailable_transform";
  if (!unavailable && error.code !== "incompatible_transform_database"
      && error.code !== "incompatible_transform_state") return false;
  const transform = dashboardCatalogTransform(workspaceId, transformId) ?? {
    id: transformId,
    name: shortId(transformId),
  };
  transform.isUnavailable = unavailable;
  transform.isIncompatible = !unavailable;
  const reason = unavailableTransformReason(error.message);
  transform.unavailabilityReason = unavailable ? reason : undefined;
  transform.incompatibilityReason = unavailable ? undefined : reason;
  transform.statusPresentation = {
    state: unavailable ? "unavailable" : "incompatible",
    label: unavailable ? "Unavailable transform" : "Incompatible transform",
    tone: "warning",
    summary: reason,
  };
  deselectUnavailableTransform(workspaceId, transform);
  if (unavailable) void refreshWorkspaceList(true);
  return true;
}

/** Clears active transform ownership before presenting one unavailable catalog entry. */
function deselectUnavailableTransform(
  workspaceId,
  transform,
  updateHistory = true): void {
  clearDashboardTransformSelection(workspaceId, updateHistory);
  void showUnavailableTransformDialog(workspaceId, transform);
}

/** Renders dashboard selection in the active dashboard view. */
function renderDashboardSelection(emptyLabel?: string) {
  const selector = document.getElementById("dashboard-context-select");
  const parent = state.currentView === "home" && homePage
    ? homePage.selectorHost : document.querySelector(".dashboard-sidebar-action-buttons");
  if (selector && parent && selector.parentElement !== parent) parent.append(selector);
  const options = dashboardContextOptions(state.workspaces, isIncompatibleTransform);
  renderDashboardContextSelector(
    "dashboard-context-select",
    options,
    dashboardContextValue(state.selectedWorkspaceId, state.selectedTransformId),
    emptyLabel ?? (options.length ? "Select transform" : "No transforms"));
  renderDashboardNavigation();
  renderBackendAvailability();
}

/** Projects navigation only from unfiltered status, retaining visibility during refreshes. */
function visibleDashboardViews(): DashboardView[] {
  return dashboardVisibleViews(
    navigationStatusUnavailable ? null : state.statusResource?.data?.content ?? null,
    navigationPageErrors,
    state.activePage?.isLoading ? state.currentView : null,
    Boolean(state.selectedTransformId));
}

/** Resolves a hidden selection without mistaking a visible load error for Review content. */
function availableDashboardView(view: DashboardView): DashboardView {
  return dashboardNavigationView(view, visibleDashboardViews(), state.statusResource?.data?.content?.review === true);
}

/** Updates navigation without changing the user's current page when new content appears. */
function renderDashboardNavigation(): void {
  const visible = visibleDashboardViews();
  for (const link of document.querySelectorAll<HTMLElement>(".nav-list [data-view-link], .dashboard-sidebar-utilities [data-view-link]")) {
    link.hidden = !visible.some(view => view === link.dataset.viewLink);
  }
  const status = navigationStatusUnavailable ? null : state.statusResource?.data;
  const transform = dashboardCatalogTransform(state.selectedWorkspaceId, state.selectedTransformId);
  const running = transformIterationRunning(status);
  const reviewable = status?.content.review === true && !running;
  applyDashboardNavigationAttention(
    state.selectedTransformId ? running ? "progress" : reviewable ? "review" : null : null,
    running ? "info" : transform?.statusPresentation?.state === "needs_review" ? "warning" : "neutral",
    `${state.selectedWorkspaceId}:${state.selectedTransformId}`,
    status?.iterationId ?? 0);
  const identity = document.querySelector<HTMLElement>(".dashboard-topbar-identity");
  if (identity) identity.hidden = state.currentView === "home";
  document.querySelector(".dashboard-sidebar-action-buttons")?.setAttribute(
    "aria-label", "Transform actions");
  if (state.currentView === "home" && homePage) {
    homePage.setHasTransforms(hasKnownDashboardTransforms());
  }
  const heading = document.querySelector<HTMLElement>(".view.active .screen-head > div");
  if (heading) {
    const name = heading.querySelector<HTMLElement>(".dashboard-selected-transform-name");
    const transform = state.selectedTransformId && !isGlobalDashboardView(state.currentView)
      ? dashboardCatalogTransform(state.selectedWorkspaceId, state.selectedTransformId) : null;
    if (transform) {
      const title = heading.querySelector("h1");
      if (title) {
        let row = title.closest<HTMLElement>(".title-row");
        if (!row) {
          row = el("div", "title-row");
          title.before(row);
          row.append(title);
        }
        row.classList.add("dashboard-selected-transform-title-row");
        const badge = name ?? dashboardSelectedTransformBadge();
        const label = badge.querySelector<HTMLElement>(".dashboard-select-option-label")!;
        label.textContent = transform.name || transform.id;
        badge.dataset.tooltip = label.textContent;
        if (!name) row.append(badge);
      }
    }
    else name?.remove();
  }
}

function dashboardSelectedTransformBadge(): HTMLElement {
  const badge = el("span", "dashboard-compact-tag dashboard-selected-transform-name");
  const label = el("span", "dashboard-select-option-label");
  badge.append(label);
  badge.tabIndex = 0;
  badge.dataset.dashboardOverflowTooltip = "";
  badge.addEventListener("mouseenter", () => showOverflowTooltip(badge, label));
  badge.addEventListener("focus", () => showOverflowTooltip(badge, label, "focus"));
  badge.addEventListener("mouseleave", hideDashboardTooltip);
  badge.addEventListener("blur", hideDashboardTooltip);
  return badge;
}

/** Renders stable chrome before the first dashboard catalog request completes. */
function renderInitialDashboardShell() {
  renderDashboardSelection("Loading…");
  renderSidebarHealth("info", "connecting");
  renderActivePageAvailability("loading");
}

/** Reason the active transform-scoped page cannot render its normal content. */
type ActivePageAvailability = "loading" | "error";

/** Empty-state copy for selected transform pages. */
const activePageEmptyCopy: Partial<Record<DashboardView, string[]>> = {
  transform: ["No contract has been defined yet."],
  progress: ["No insights are available yet.", "No events have been recorded yet."],
  review: ["No changes to review yet."],
  evidence: ["No evidence has been collected yet."],
  diff: ["No source changes have been recorded yet."],
};

/** Shows one compact state row under each primary panel heading for the active page. */
function renderActivePageAvailability(kind: ActivePageAvailability, detail?: string): void {
  if (state.currentView === "home") return;
  const controlsTooltip = kind === "loading"
    ? "Disabled during loading"
    : "Disabled while data is unavailable";
  if (state.currentView === "health") {
    clearDashboardPageAvailability("health");
    state.dashboardHealthError = kind === "error" && !state.backendUnavailableReason
      ? detail || dashboardLoadFallbackMessage : null;
    renderHealth(null, catalogLoadError);
    renderUnavailableDashboardControls("health", controlsTooltip);
    installResponsiveControlBars();
    return;
  }
  const messages = kind === "error"
    ? [detail || dashboardLoadFallbackMessage]
    : [];
  renderDashboardPageAvailability(state.currentView, messages, kind);
  renderUnavailableDashboardControls(state.currentView, controlsTooltip);
  installResponsiveControlBars();
}

/** Preserves cached Events insights while its uncached timeline page loads. */
function renderActivePageLoading(): void {
  if (state.currentView === "progress" && activeEventInsights()) {
    renderDashboardPanelAvailability("progress", [".event-stream-panel"], [], "loading");
    return;
  }
  renderActivePageAvailability("loading");
}

/** Returns compact loaded-empty copy only when the canonical page data is genuinely empty. */
function readyEmptyPageMessages(model: unknown): string[] | null {
  const page = model as LooseRecord;
  if (state.currentView === "transform") {
    return page?.contract || page?.error ? null : activePageEmptyCopy.transform;
  }
  if (state.currentView === "review") {
    const rootGroupCount = Array.isArray(page?.rootGroupKeys) ? page.rootGroupKeys.length : 0;
    const validationCount = Array.isArray(page?.findings?.validations)
      ? page.findings.validations.length
      : 0;
    return norm(page?.status) !== "pending"
      && rootGroupCount === 0
      && Number(page?.changeCount ?? 0) === 0
      && validationCount === 0
      ? activePageEmptyCopy.review
      : null;
  }
  if (state.currentView === "evidence") {
    const evidence = page?.evidence ?? {};
    const count = ["validations", "patterns", "issues"]
      .reduce((total, key) => total + (Array.isArray(evidence[key]) ? evidence[key].length : 0), 0);
    return count === 0 ? activePageEmptyCopy.evidence : null;
  }
  if (state.currentView === "diff") {
    const files = Array.isArray(page?.files) ? page.files : [];
    return files.length === 0 ? activePageEmptyCopy.diff : null;
  }
  if (state.currentView === "progress") {
    const eventCount = Math.max(Number(page?.totalCount ?? 0), Array.isArray(page?.events) ? page.events.length : 0);
    return eventCount === 0 && !activeEventInsights()
      ? activePageEmptyCopy.progress
      : null;
  }
  return null;
}

/** Renders a git provider badge for compact remote displays. */
function gitRemoteBadge(provider) {
  return provider ? el("span", `dashboard-remote-badge ${provider.toLowerCase()}`, provider) : null;
}

/** Renders the dashboard context group header. */
function dashboardContextGroupHeader(optionItem: DashboardContextOption, groupOptions: DashboardContextOption[] = []) {
  const group = String(optionItem.group ?? "").trim();
  const remote = gitRemoteDisplayInfo(group);
  const row = el("div", `dashboard-select-group-label ${
    group === "Unavailable" ? "dashboard-context-unavailable-group"
      : group === "Incompatible" ? "dashboard-context-incompatible-group" : "dashboard-context-group-path"}`);
  row.tabIndex = 0;
  const heading = el("span", "dashboard-context-group-heading");
  heading.append(dashboardContextScrollLabel(
    remote.display || group || "Workspaces", "dashboard-context-group-path-label", row));
  const badge = gitRemoteBadge(remote.provider);
  if (badge) heading.append(badge);
  row.append(heading);
  const deleteButton = dashboardContextDeleteGroupButton(group, groupOptions);
  if (deleteButton) row.append(deleteButton);
  return row;
}

/** Renders one destructive action for the currently listed transforms in a group. */
function dashboardContextDeleteGroupButton(group: string, options: DashboardContextOption[]): HTMLButtonElement | null {
  const deletable = options.filter(option => option.workspaceId && option.transformId);
  if (!deletable.length) return null;
  const button = el("button", "dashboard-context-delete dashboard-context-delete-all");
  button.type = "button";
  button.disabled = deletable.some(option => state.deletingTransformIds.has(option.transformId));
  button.dataset.dashboardDeleteGroup = group;
  const label = group === "Unavailable" || group === "Incompatible"
    ? `Delete all ${group.toLowerCase()} transforms`
    : `Delete all transforms in ${gitRemoteDisplayInfo(group).display || group}`;
  button.title = "Delete all transforms in the group";
  button.setAttribute("aria-label", label);
  button.append(icon("x"));
  return button;
}

/** Renders the dashboard context option subtitle. */
function dashboardContextOptionSubtitle(optionItem) {
  const date = optionItem.timestamp ? formatShortDate(optionItem.timestamp) : "";
  const timestamp = optionItem.timestamp ? formatClock(optionItem.timestamp) : "";
  if (!optionItem.currentStatus && !optionItem.statusPresentation && !timestamp) return el("span", "dashboard-select-option-subtitle", "");
  const row = el("span", "dashboard-select-option-subtitle dashboard-context-status-row");
  row.append(dashboardContextStatusDot(optionItem));
  if (timestamp) {
    const timestampNode = el("span", "dashboard-context-status-timestamp", `· ${date} · ${timestamp}`);
    row.append(timestampNode);
  }
  return row;
}

/** Renders the dashboard context option status dot. */
function dashboardContextStatusDot(optionItem) {
  const label = dashboardContextStatusLabel(optionItem);
  const node = el("span", `status-dot-label ${dashboardContextStatusTone(optionItem)}`);
  node.append(el("span", "", label));
  return node;
}

function dashboardContextStatusTone(optionItem: DashboardContextOption): string {
  const presentation = optionItem.statusPresentation ?? {
    state: optionItem.currentStatus,
    label: optionItem.currentStatus,
  };
  return toneClass(statusPresentationTone(presentation));
}

/** Returns the compact transform status shown in the dashboard selector. */
function dashboardContextStatusLabel(optionItem) {
  const presentation = optionItem.statusPresentation ?? {
    state: optionItem.currentStatus,
    label: optionItem.currentStatus,
  };
  const status = String(
    presentation?.state
    ?? presentation?.label
    ?? optionItem.currentStatus
    ?? "unknown");
  return lowerInitialLabel(titleLabel(status.replaceAll("_", " ")));
}

/** Renders the shared picker trigger for Home or the sidebar. */
function renderDashboardContextSelector(id: string, options: DashboardContextOption[], selectedValue: string, emptyLabel: string) {
  const host = document.getElementById(id);
  if (!host) return;
  const selected = selectedValue
    ? options.find(option => option.value === selectedValue) ?? null
    : null;
  const label = selected?.label ?? emptyLabel;
  host.classList.toggle("disabled", !hasKnownDashboardTransforms() || Boolean(catalogLoadError));
  if (catalogLoadError) {
    const error = catalogLoadError.trim().replace(/\.+$/u, "");
    host.dataset.dashboardControlTooltip = "";
    host.dataset.tooltip = error;
    host.dataset.tooltipError = "";
    host.dataset.tooltipPlacement = "below";
    host.tabIndex = 0;
    host.setAttribute("aria-description", error);
  }
  else {
    delete host.dataset.dashboardControlTooltip;
    delete host.dataset.tooltip;
    delete host.dataset.tooltipError;
    delete host.dataset.tooltipPlacement;
    host.removeAttribute("tabindex");
    host.removeAttribute("aria-description");
  }
  const sidebar = Boolean(host.closest(".dashboard-sidebar-actions"));
  const button = el("button", sidebar
    ? "dashboard-select-button dashboard-context-button"
    : "dashboard-button dashboard-icon-button");
  button.type = "button";
  button.dataset.dashboardSelectToggle = id;
  button.disabled = !hasKnownDashboardTransforms() || Boolean(catalogLoadError);
  if (sidebar) button.setAttribute("aria-haspopup", "dialog");
  button.setAttribute("aria-expanded", String(sidebar
    ? Boolean(contextPickerDialog?.open) : Boolean(homePage?.existingPickerOpen())));
  button.setAttribute("aria-controls", sidebar ? "dashboard-context-dialog" : "dashboard-home-existing-picker-host");
  const pickerLabel = "Select existing transform or review";
  button.setAttribute("aria-label", selected ? `${pickerLabel}: ${label}` : pickerLabel);
  if (sidebar) {
    button.classList.add("dashboard-icon-button", "dashboard-icon-select-button", "dashboard-segmented-option");
    button.append(icon("list"));
    button.dataset.tooltip = pickerLabel;
    button.dataset.dashboardButtonTooltip = "";
    button.dataset.tooltipPlacement = "below";
  }
  else button.append(icon(homePage?.existingPickerOpen() ? "chevron-up" : "chevron-down"));
  if (catalogLoadError) {
    button.dataset.tooltip = host.dataset.tooltip;
    button.dataset.tooltipError = "";
    button.dataset.dashboardButtonTooltip = "";
    button.dataset.tooltipPlacement = "below";
  }
  host.replaceChildren(button);
}

/** Builds the grouped catalog for the modal or embedded picker. */
function dashboardContextMenu(id: string, options: DashboardContextOption[], selectedValue: string, emptyLabel: string): HTMLElement {
  const menu = el(
    "div",
    "dashboard-select-menu dashboard-select-menu-panel dashboard-context-menu");
  menu.id = id;
  menu.setAttribute("role", "listbox");
  menu.setAttribute("aria-label", "Select transform");
  menu.addEventListener("wheel", handleSelectDropdownMenuWheel, { passive: false });
  menu.addEventListener("scroll", handleSelectDropdownMenuScroll, { capture: true, passive: true });
  if (!options.length) {
    menu.append(el("p", "dashboard-overlay-message", emptyLabel));
    return menu;
  }
  const nodes = [];
  let currentGroup = null;
  for (const optionItem of options) {
    if (optionItem.group && optionItem.group !== currentGroup) {
      currentGroup = optionItem.group;
      nodes.push(dashboardContextGroupHeader(
        optionItem,
        options.filter(candidate => candidate.group === currentGroup)));
    }
    const option = el("div", "dashboard-select-option dashboard-context-option");
    const disabled = Boolean(optionItem.disabled);
    option.tabIndex = disabled ? -1 : 0;
    option.classList.toggle("has-delete", Boolean(optionItem.workspaceId && optionItem.transformId));
    option.classList.toggle("disabled", disabled);
    option.classList.toggle("incompatible", Boolean(optionItem.incompatible));
    option.classList.toggle("unavailable", Boolean(optionItem.unavailable));
    option.dataset.dashboardSelectName = "context";
    option.dataset.dashboardSelectValue = optionItem.value;
    option.setAttribute("role", "option");
    option.setAttribute("aria-disabled", String(disabled));
    option.setAttribute("aria-selected", String(optionItem.value === selectedValue));
    option.append(
      dashboardSelectionCheck(optionItem.value === selectedValue),
      div([
        div([dashboardContextScrollLabel(optionItem.label, "dashboard-select-option-label", option)]),
        dashboardContextOptionSubtitle(optionItem),
      ]),
      dashboardContextDeleteButton(optionItem));
    nodes.push(option);
  }
  menu.append(...nodes);
  return menu;
}

/** Creates one independently scrollable context label with keyboard navigation. */
function dashboardContextScrollLabel(value: string, className: string, owner: HTMLElement): HTMLElement {
  const label = el("span", `${className} dashboard-context-scroll-label`, value);
  owner.addEventListener("keydown", event => {
    if (event.target !== owner || (event.key !== "ArrowLeft" && event.key !== "ArrowRight")) return;
    event.preventDefault();
    event.stopPropagation();
    label.scrollLeft += event.key === "ArrowLeft" ? -40 : 40;
  });
  return label;
}

/** Renders the destructive transform delete control for one dashboard context option. */
function dashboardContextDeleteButton(optionItem) {
  if (!optionItem.workspaceId || !optionItem.transformId) return null;
  const deleting = state.deletingTransformIds.has(optionItem.transformId);
  const button = el("button", "dashboard-context-delete");
  button.type = "button";
  button.disabled = deleting;
  button.dataset.dashboardDeleteWorkspace = optionItem.workspaceId;
  button.dataset.dashboardDeleteTransform = optionItem.transformId;
  button.dataset.dashboardDeleteLabel = optionItem.label ?? optionItem.transformId;
  const label = deleting
    ? `Deleting ${optionItem.label ?? "transform"}`
    : `Delete transform ${optionItem.label ?? optionItem.transformId}`;
  button.title = "Delete transform";
  button.setAttribute("aria-label", label);
  button.append(icon("x"));
  return button;
}

/** Selects dashboard context and synchronizes active page state. */
function selectDashboardContext(name, value) {
  if (name !== "context") return;
  const [kind, first, ...rest] = String(value ?? "").split(":");
  if (kind === "workspace") {
    const transformId = rest.join(":");
    if (transformId && first === state.selectedWorkspaceId && transformId === state.selectedTransformId) {
      clearDashboardTransformSelection(first);
    }
    else {
      void selectDashboardTransform(first, transformId);
    }
  }
}

/** Finds one exact transform summary in the current workspace catalog. */
function dashboardCatalogTransform(workspaceId, transformId) {
  const workspace = state.workspaces.find(item =>
    item.workspace?.workspaceId === workspaceId);
  return workspace?.transforms?.find(transform =>
    transform.id === transformId) ?? null;
}

/** Explains one unavailable transform and offers explicit deletion. */
async function showUnavailableTransformDialog(workspaceId, transform): Promise<void> {
  const transformId = transform?.id;
  if (!workspaceId || !transformId) return;
  const display = transform.name || shortId(transformId);
  const reason = unavailableTransformReason(transform.unavailabilityReason
    ?? transform.incompatibilityReason
    ?? transform.statusPresentation?.reason
    ?? transform.statusPresentation?.summary
    ?? "This transform is unavailable to the current Compose build.");
  const presentation = unavailableTransformPresentation(display, reason);
  const message = el("div", "dashboard-unavailable-transform-message");
  message.append(
    el(
      "p",
      "",
      `${presentation.summary} Delete the saved transform state? Source file changes will not be reverted.`),
    el("p", "", `Error: ${presentation.error}`));
  const confirmed = await confirmDashboardAction({
    title: "Unable to open transform",
    detail: "",
    confirmLabel: "Delete",
    confirmValue: "delete",
    cancelLabel: "Close",
    iconName: "metric-alert",
    tone: "danger",
    content: [message],
  });
  if (confirmed) {
    await deleteDashboardTransform(
      workspaceId,
      transformId,
      display,
      true);
  }
}

/** Removes backend cleanup guidance from an incompatibility diagnosis owned by this dialog. */
function unavailableTransformReason(value): string {
  return String(value ?? "")
    .replace(/\s*Delete and recreate the transform state\.\s*$/u, "")
    .trim();
}

/** Separates one incompatibility diagnosis into readable summary and error paragraphs. */
function unavailableTransformPresentation(
  display,
  reason): { summary: string; error: string } {
  const schemaPrefix = /^Transform database `[^`]+` uses an incompatible schema\.\s*/u;
  if (schemaPrefix.test(reason)) {
    return {
      summary: `Transform "${display}" uses an incompatible schema.`,
      error: reason.replace(schemaPrefix, "").trim(),
    };
  }
  return {
    summary: `Transform "${display}" is unavailable.`,
    error: reason,
  };
}

/** Removes one transform from the locally rendered dashboard context. */
function removeTransformFromDashboardContext(workspaceId, transformId) {
  const workspace = state.workspaces.find(item => item.workspace?.workspaceId === workspaceId);
  if (!workspace || !Array.isArray(workspace.transforms)) return false;
  const transforms = workspace.transforms;
  const nextTransforms = transforms.filter(transform => transform.id !== transformId);
  if (nextTransforms.length === transforms.length) return false;
  workspace.transforms = nextTransforms;
  return true;
}

/** Deletes one transform from dashboard storage and removes it from the rendered context. */
async function deleteDashboardTransformEndpoint(workspaceId, transformId): Promise<void> {
  await deleteJson(`/api/workspaces/${encodeURIComponent(workspaceId)}/transforms/${encodeURIComponent(transformId)}`, "delete-transform");
  removeTransformFromDashboardContext(workspaceId, transformId);
}

/** Clears transform ownership and returns to the start page. */
function clearDashboardTransformSelection(workspaceId, updateHistory = true): void {
  resetTransformState();
  state.selectedWorkspaceId = workspaceId;
  state.selectedTransformId = null;
  resetCurrentTransformResourceCache(workspaceId, null);
  renderDashboardSelection();
  setView("home", new URLSearchParams(), updateHistory, false);
}

/** Requests destructive transform confirmation through the dashboard-native dialog. */
function confirmDashboardTransformDelete(display): Promise<boolean> {
  return confirmDashboardAction({
    title: "Delete transform?",
    detail: `Delete transform "${display}"? The transform and all associated state will be removed. Source file changes will not be reverted.`,
    confirmLabel: "Delete",
    confirmValue: "delete",
    iconName: "metric-alert",
    tone: "danger",
  });
}

/** Deletes a transform from dashboard storage after explicit confirmation. */
async function deleteDashboardTransform(
  workspaceId,
  transformId,
  label,
  confirmationAlreadyShown = false) {
  if (!workspaceId || !transformId || state.deletingTransformIds.has(transformId)) return;
  const display = label || shortId(transformId);
  const wasSelected = state.selectedWorkspaceId === workspaceId && state.selectedTransformId === transformId;
  const confirmed = confirmationAlreadyShown
    || await confirmDashboardTransformDelete(display);
  if (!confirmed) return;
  const preserveHealth = state.currentView === "health";
  if (preserveHealth) {
    stopDashboardHealthRefresh();
    state.activePage?.pause();
  }
  state.deletingTransformIds.add(transformId);
  if (!wasSelected) removeTransformFromDashboardContext(workspaceId, transformId);
  renderDashboardSelection();
  try {
    await deleteDashboardTransformEndpoint(workspaceId, transformId);
    if (wasSelected) clearDashboardTransformSelection(workspaceId);
    await refreshWorkspaceList(true);
    renderDashboardSelection();
    setConnection("connected", "success");
  } catch (error) {
    console.warn("Failed to delete dashboard transform.", error);
    await refreshWorkspaceList().catch(loadError => {
      console.warn("Failed to reload dashboard context after delete failure.", loadError);
    });
    showDashboardActionError(
      "Couldn't delete transform",
      dashboardActionErrorMessage(
        error,
        "The transform could not be deleted."));
    renderDashboardSelection();
  } finally {
    state.deletingTransformIds.delete(transformId);
    renderDashboardSelection();
    if (preserveHealth && !state.deletingTransformIds.size) scheduleDashboardHealthRefresh();
  }
}

/** Deletes the transforms in one context group after a shared confirmation. */
async function deleteDashboardTransformGroup(group: string): Promise<void> {
  const options = dashboardContextOptions(state.workspaces, isIncompatibleTransform)
    .filter(option => option.group === group && option.workspaceId && option.transformId
      && !state.deletingTransformIds.has(option.transformId));
  if (!options.length) return;
  const count = options.length;
  const display = gitRemoteDisplayInfo(group).display || group;
  const confirmed = await confirmDashboardAction({
    title: group === "Unavailable" || group === "Incompatible"
      ? `Delete ${count === 1 ? `${group.toLowerCase()} transform` : `all ${group.toLowerCase()} transforms`}?`
      : `Delete ${count === 1 ? "transform" : "all transforms"} in "${display}"?`,
    detail: `${count === 1 ? "The transform" : `All ${count} transforms`} and all associated state will be removed. Source file changes will not be reverted.`,
    confirmLabel: "Delete",
    confirmValue: "delete",
    iconName: "metric-alert",
    tone: "danger",
  });
  if (!confirmed) return;
  const preserveHealth = state.currentView === "health";
  if (preserveHealth) {
    stopDashboardHealthRefresh();
    state.activePage?.pause();
  }
  const failures = [];
  for (const option of options) state.deletingTransformIds.add(option.transformId);
  renderDashboardSelection();
  try {
    for (const option of options) {
      try {
        await deleteDashboardTransformEndpoint(option.workspaceId, option.transformId);
        if (state.selectedWorkspaceId === option.workspaceId && state.selectedTransformId === option.transformId) {
          clearDashboardTransformSelection(option.workspaceId);
        }
      } catch (error) {
        failures.push(option.label || option.transformId);
        console.warn("Failed to delete dashboard transform in group.", error);
      }
    }
    await refreshWorkspaceList(true);
    renderDashboardSelection();
    if (failures.length) {
      showDashboardActionError(
        "Couldn't delete every transform in the group",
        `${failures.length} ${failures.length === 1 ? "transform remains" : "transforms remain"}.`);
    } else {
      setConnection("connected", "success");
    }
  } finally {
    for (const option of options) state.deletingTransformIds.delete(option.transformId);
    renderDashboardSelection();
    if (preserveHealth && !state.deletingTransformIds.size) scheduleDashboardHealthRefresh();
  }
}

/** Rebuilds the Compose database index after explicit confirmation. */
async function rebuildDashboardDatabase(disabledReason = ""): Promise<void> {
  const confirmed = await confirmDashboardAction({
    title: "Rebuild compose database?",
    detail: disabledReason || "The compose database will be deleted and recreated. Readable transforms will be restored; unreadable transform databases will be permanently deleted. Previously transformed source files are not affected.",
    confirmLabel: "Rebuild",
    confirmValue: "rebuild",
    iconName: "metric-alert",
    tone: "danger",
    canConfirm: disabledReason ? () => false : undefined,
  });
  if (!confirmed) return;
  try {
    await postActionJson("/api/database/rebuild", "rebuild-database");
    state.workspaces = [];
    catalogLoadError = null;
    await refreshWorkspaceList();
    await selectDashboardTransform(
      state.selectedWorkspaceId,
      state.selectedTransformId,
      { updateHistory: false });
    setConnection("connected", "success");
  } catch (error) {
    showDashboardActionError(
      "Couldn't rebuild database",
      dashboardActionErrorMessage(
        error,
        "The Compose database could not be rebuilt."));
  }
}

/** Returns an actionable message for dashboard mutations, hiding browser transport wording. */
function dashboardActionErrorMessage(error, fallback, retrySafe = false) {
  const message = error instanceof Error
    ? error.message.trim()
    : "";
  if (["load failed", "failed to fetch", "network request failed"]
      .includes(norm(message))) {
    if (retrySafe) return "The dashboard connection was interrupted. Please retry.";
    return "The dashboard connection was interrupted. Refresh and verify the current state before retrying.";
  }
  return message || fallback;
}

/** Opens standalone contract authoring and navigates to the saved transform. */
async function createDashboardTransform(button: HTMLButtonElement): Promise<void> {
  if (button.disabled) return;
  const restoreKeyboardFocus = button.matches(":focus-visible");
  button.disabled = true;
  pendingShellActions.add(button.id);
  closeSelectDropdowns();
  let created = false;
  try {
    const result = await showTransformContractDialog({ operation: "create" });
    if (!result) return;
    created = true;
    await refreshWorkspaceList(true);
    if (!dashboardCatalogTransform(result.workspaceId, result.transformId)) {
      throw new Error("The new transform could not be loaded. Refresh the page to find it.");
    }
    window.location.hash = `#transform?${new URLSearchParams({
      workspace: result.workspaceId, transform: result.transformId,
    })}`;
  }
  catch (error) {
    showDashboardActionError(
      created ? "Transform created, but the dashboard could not refresh" : "Couldn't create transform",
      dashboardActionErrorMessage(error, "The transform could not be created."));
  }
  finally {
    pendingShellActions.delete(button.id);
    renderBackendAvailability();
    if (restoreKeyboardFocus && !document.querySelector("dialog[open]")) button.focus({ preventScroll: true });
  }
}

/** Starts a separate existing-change review and opens its standard Progress view. */
async function startDashboardReview(button: HTMLButtonElement): Promise<void> {
  if (button.disabled) return;
  const restoreKeyboardFocus = button.matches(":focus-visible");
  button.disabled = true;
  pendingShellActions.add(button.id);
  closeSelectDropdowns();
  let started = false;
  try {
    const result = await showReviewStartDialog();
    if (!result) return;
    started = true;
    await refreshWorkspaceList(true);
    if (!dashboardCatalogTransform(result.workspaceId, result.transformId)) {
      throw new Error("The new review could not be loaded. Refresh the page to find it.");
    }
    window.location.hash = `#progress?${new URLSearchParams({
      workspace: result.workspaceId, transform: result.transformId,
    })}`;
  }
  catch (error) {
    showDashboardActionError(
      started ? "Review started, but the dashboard could not refresh" : "Couldn't start review",
      dashboardActionErrorMessage(error, "The review could not be started."));
  }
  finally {
    pendingShellActions.delete(button.id);
    renderBackendAvailability();
    if (restoreKeyboardFocus && !document.querySelector("dialog[open]")) button.focus({ preventScroll: true });
  }
}

/** Opens global preferences while retaining the active page and transform. */
async function openDashboardSettings(button: HTMLButtonElement): Promise<void> {
  if (button.disabled) return;
  const restoreKeyboardFocus = button.matches(":focus-visible");
  button.disabled = true;
  pendingShellActions.add(button.id);
  closeSelectDropdowns();
  try {
    await showDashboardSettingsDialog();
  }
  catch (error) {
    showDashboardActionError("Couldn't open Settings",
      dashboardActionErrorMessage(error, "Dashboard preferences could not be loaded."));
  }
  finally {
    pendingShellActions.delete(button.id);
    button.disabled = false;
    if (restoreKeyboardFocus && !document.querySelector("dialog[open]")) button.focus({ preventScroll: true });
  }
}

/** Keeps Contract actions and an open edit form aligned with live queue status. */
function refreshContractActions(): void {
  if (state.currentView !== "transform") return;
  renderContractActions(activePageData<TransformContractResponse>());
  document.getElementById("dashboard-confirm-dialog")?.dispatchEvent(new Event("change"));
}

/** Edits the latest saved contract or creates a separate transform after a workspace change. */
async function editDashboardTransform(): Promise<void> {
  const page = state.activePage;
  const status = state.statusResource?.data;
  if (!page || !status || transformIterationRunning(status)) return;
  const session = activePageSession();
  if (session.contractEditing || session.transformRunStarting) return;
  session.contractEditing = true;
  refreshContractActions();
  let saved = false;
  try {
    const latest = await getJson<TransformContractResponse>(scopedApiPath("contract"));
    if (state.activePage !== page) return;
    if (!latest.canEdit || !latest.contract || !latest.digest) {
      throw new Error("The transform cannot be edited right now. Wait until its queues are idle and try again.");
    }
    const result = await showTransformContractDialog({
      operation: "edit",
      defaults: {
        ...latest.contract,
        workspaceDirectory: latest.workspaceDirectory,
        expectedDigest: latest.digest,
      },
    }, () => state.activePage === page);
    if (!result) return;
    saved = true;
    if (state.activePage !== page) return;
    await refreshWorkspaceList(true);
    if (state.activePage !== page) return;
    if (result.workspaceId !== state.selectedWorkspaceId || result.transformId !== state.selectedTransformId) {
      window.location.hash = `#transform?${new URLSearchParams({
        workspace: result.workspaceId, transform: result.transformId,
      })}`;
    }
    else {
      clearCurrentTransformResourceCache(["contract"]);
      page.invalidate();
      state.statusResource?.invalidate();
      await loadTransformStatus();
      if (state.activePage === page) await loadActivePage();
    }
  }
  catch (error) {
    if (state.activePage !== page) return;
    showDashboardActionError(
      saved ? "Transform saved, but the dashboard could not refresh" : "Couldn't edit transform",
      dashboardActionErrorMessage(error, "The transform could not be saved."));
  }
  finally {
    session.contractEditing = false;
    if (state.activePage === page) refreshContractActions();
  }
}

/** Starts an explicitly confirmed transform iteration without review feedback. */
async function runDashboardTransform(): Promise<void> {
  const page = state.activePage;
  const status = state.statusResource?.data;
  if (!page || !status || transformIterationRunning(status)) return;
  if (status.content.review) return;
  const session = activePageSession();
  if (session.contractEditing || session.transformRunStarting) return;
  session.transformRunStarting = true;
  refreshContractActions();
  try {
    const selection = await showIterationConfigurationDialog(null, () => state.activePage === page);
    if (!selection || state.activePage !== page) return;
    if (state.statusResource?.data?.content.review) {
      throw new Error("Review is now available. Start the next iteration from the Review page.");
    }
    const route = progressRoute();
    await postActionJson<{ started: boolean; iterationId: number }>(
      scopedApiPath("iteration"),
      "start-transform-iteration",
      {
        ...selection.agentOptions,
        guidance: selection.guidance || undefined,
        initialContextKinds: selection.initialContextKinds,
        selectedTargetIds: selection.selectedTargetIds,
        expectedContractDigest: selection.expectedContractDigest,
      });
    if (state.activePage === page) {
      state.statusResource?.invalidate();
      await loadTransformStatus();
      if (state.activePage === page) window.location.hash = route;
    }
  }
  catch (error) {
    if (state.activePage === page) {
      showDashboardActionError("Couldn't start transform",
        dashboardActionErrorMessage(error, "The transform iteration could not be started."));
    }
  }
  finally {
    session.transformRunStarting = false;
    if (state.activePage === page) refreshContractActions();
  }
}

/** Creates the status resource for the selected transform when needed. */
function ensureStatusResource(): SequencedResource<TransformStatusSnapshot> {
  if (!state.statusResource) {
    state.statusResource = new SequencedResource(signal =>
      getJson<TransformStatusSnapshot>(scopedApiPath("status"), signal));
  }
  return state.statusResource;
}

/** Loads transform status retained across page navigation. */
async function loadTransformStatus(minimumSequence = 0): Promise<boolean> {
  const resource = ensureStatusResource();
  let requestRevision = resource.revision;
  try {
    const request = resource.load(minimumSequence);
    requestRevision = resource.revision;
    const status = await request;
    if (state.statusResource !== resource) return false;
    state.lastEventSequence = Math.max(state.lastEventSequence, status.lastEventSequence);
    navigationStatusUnavailable = false;
    renderDashboardNavigation();
    refreshContractActions();
    if (state.currentView === "progress") renderProgressActions();
    if (state.currentView === "diff" && activeChangesModel()) renderDiffSummaryPills();
    return true;
  }
  catch (error) {
    if (state.statusResource !== resource || resource.revision !== requestRevision
      || SequencedResource.isCancellation(error)) return false;
    if (handleSelectedTransformUnavailable(error)) return false;
    console.warn("Failed to load transform status.", error);
    navigationStatusUnavailable = true;
    renderDashboardNavigation();
    renderActivePageError(error);
    return false;
  }
}

/** Captures one focused text control immediately before a preserving rerender. */
function captureDashboardTextFocus(): DashboardTextFocus | null {
  const active = document.activeElement;
  if (!(active instanceof HTMLInputElement || active instanceof HTMLTextAreaElement)
    || !active.id) return null;
  return {
    id: active.id,
    start: active.selectionStart,
    end: active.selectionEnd,
    direction: active.selectionDirection,
    scrollLeft: active.scrollLeft,
    scrollTop: active.scrollTop,
  };
}

/** Restores one focused text control and its selection after rerendering. */
function restoreDashboardTextFocus(focus: DashboardTextFocus | null): void {
  if (!focus) return;
  const control = document.getElementById(focus.id);
  if (!(control instanceof HTMLInputElement || control instanceof HTMLTextAreaElement)) return;
  control.focus({ preventScroll: true });
  if (focus.start !== null && focus.end !== null) {
    control.setSelectionRange(focus.start, focus.end, focus.direction ?? undefined);
  }
  control.scrollLeft = focus.scrollLeft;
  control.scrollTop = focus.scrollTop;
}

/** Replaces and loads the resource for the current active view. */
async function loadActivePage(
  minimumSequence = 0,
  options: ActivePageLoadOptions = {}): Promise<boolean> {
  if (state.currentView === "home") return false;
  if (state.backendUnavailableReason) {
    renderActivePageError(new Error(state.backendUnavailableReason));
    return false;
  }
  const {
    replaceResource = false,
    preserveFocus = false,
  } = options;
  const transformScoped = !isGlobalDashboardView(state.currentView);
  if ((transformScoped && (!state.selectedWorkspaceId || !state.selectedTransformId))
    || document.visibilityState !== "visible") return false;
  const availableView = availableDashboardView(state.currentView);
  if (availableView !== state.currentView) {
    setView(availableView, new URLSearchParams(), true, false);
  }
  if (replaceResource) {
    if (state.activePage?.key === "review") disposeReviewBulkViewport();
    state.activePage?.dispose();
    state.activePage = null;
  }
  if (!state.activePage || state.activePage.key !== state.currentView) {
    if (state.activePage?.key === "review") disposeReviewBulkViewport();
    state.activePage?.dispose();
    state.activePage = createPageResource(state.currentView, state);
  }
  const resource = state.activePage;
  let requestRevision = resource.revision;
  const page = state.currentView;
  const progressTargetSequence = page === "progress"
    ? pendingProgressTargetSequence
    : null;
  const refreshProgressTargets = page === "progress"
    && (resource.data === null || progressTargetSequence !== null);
  const navigationRestore = pendingNavigationRestore;
  pendingNavigationRestore = null;
  if (!resource.data) renderActivePageLoading();
  try {
    if (page === "progress") warmProgressTargetPage();
    const request = resource.load(minimumSequence);
    requestRevision = resource.revision;
    await request;
    if (state.activePage !== resource) return false;
    const modelError = page === "transform"
      ? (resource.data as TransformContractResponse)?.error
      : null;
    if (modelError) navigationPageErrors.set(page, String(modelError));
    else navigationPageErrors.delete(page);
    renderDashboardNavigation();
    const availableView = availableDashboardView(page);
    if (availableView !== page) {
      setView(availableView);
      return false;
    }
    if (state.currentView === "health") {
      state.dashboardHealth = resource.data as DashboardRuntimeHealth;
      state.dashboardHealthError = null;
      renderBackendAvailability();
      setConnection("connected", "success");
    }
    if (navigationRestore) restoreNavigationFrame(navigationRestore, resource);
    state.lastEventSequence = Math.max(state.lastEventSequence, resource.lastEventSequence);
    if (state.currentView === "progress") {
      const progressResource = resource as unknown as ProgressPageResource;
      const supplemental = await loadProgressSupplementalResources(progressResource);
      if (state.activePage !== resource) return false;
      clearDashboardPageAvailability("progress");
      renderEvents((resource.data as TransformDashboardEventPage).events);
      renderProgressSupplementalAvailability(supplemental);
      if (refreshProgressTargets) {
        const refreshed = await reloadProgressTargetResources(
          Math.max(minimumSequence, progressTargetSequence ?? 0));
        if (state.activePage !== resource) return false;
        if (refreshed
          && progressTargetSequence !== null
          && pendingProgressTargetSequence !== null
          && pendingProgressTargetSequence <= progressTargetSequence) {
          pendingProgressTargetSequence = null;
        }
      }
    }
    const focus = preserveFocus ? captureDashboardTextFocus() : null;
    try {
      if (page === "progress") renderActivePageChrome();
      else renderActivePage();
    }
    finally {
      restoreDashboardTextFocus(focus);
    }
    return true;
  }
  catch (error) {
    if (state.activePage !== resource || resource.revision !== requestRevision
      || PageResource.isCancellation(error)) return false;
    if (state.currentView === "health") {
      state.dashboardHealthError = error instanceof Error ? error.message : dashboardLoadFallbackMessage;
      renderBackendAvailability();
      setConnection("disconnected", "error");
    }
    navigationPageErrors.set(page, error instanceof Error ? error.message : dashboardLoadFallbackMessage);
    renderDashboardNavigation();
    renderActivePageError(error);
    if (transformScoped
      && state.activePage === resource
      && resource.needsRefresh
      && document.visibilityState === "visible") {
      scheduleResourceRefresh(resourceRefreshRetryDelayMilliseconds);
    }
    return false;
  }
}

/** Renders shell chrome without repainting page content. */
function renderActivePageChrome(): void {
  renderDashboardSelection();
  renderSidebarHealth(state.connectionTone, state.connectionLabel);
}

/** Renders shell chrome and only the active page. */
function renderActivePage(): void {
  if (state.backendUnavailableReason) {
    renderActivePageError(new Error(state.backendUnavailableReason));
    return;
  }
  const model = state.currentView === "diff" ? activeChangesModel() : activePageModel();
  renderActivePageChrome();
  const pageError = navigationPageErrors.get(state.currentView);
  if (pageError) {
    renderActivePageAvailability("error", pageError);
    return;
  }
  if (!model) return;
  clearDashboardPageAvailability(state.currentView);
  if (state.currentView === "transform") renderContract(model as TransformContractResponse);
  else if (state.currentView === "health") {
    renderHealth(model as DashboardRuntimeHealth, catalogLoadError);
  }
  else if (state.currentView === "review") {
    const review = model as ReviewPage;
    renderReview(review);
    const status = state.statusResource?.data;
    if (!navigationStatusUnavailable && status?.content.review && !transformIterationRunning(status)
      && (review.status === "ready" || review.status === "partial")
      && (review.sourceIterationId ?? 0) === (status.iterationId ?? 0)) {
      acknowledgeDashboardReview(
        `${state.selectedWorkspaceId}:${state.selectedTransformId}`,
        status.iterationId ?? 0);
      renderDashboardNavigation();
    }
  }
  else if (state.currentView === "evidence") renderEvidence(model as TransformEvidenceCatalog);
  else if (state.currentView === "diff") renderDiff(model as TransformDashboardChanges);
  else if (state.currentView === "progress") renderProgress(model as TransformDashboardEventPage);
  const modelError = state.currentView === "transform" ? (model as LooseRecord)?.error : null;
  const emptyMessages = modelError ? null : readyEmptyPageMessages(model);
  if (modelError) renderDashboardPageAvailability(state.currentView, [String(modelError)], "error");
  else if (emptyMessages) renderDashboardPageAvailability(state.currentView, emptyMessages, "empty");
  requestAnimationFrame(updateContractLayout);
}

/** Applies one compact invalidation without retaining its event payload. */
function handleInvalidation(invalidation: TransformDashboardInvalidation): void {
  const sequence = validateResourceSequence(invalidation.sequence);
  if (!shouldAcceptDashboardInvalidation(state.lastEventSequence, sequence)) return;
  state.lastEventSequence = Math.max(state.lastEventSequence, sequence);
  const resources = new Set<string>(invalidation.resources);
  if (resources.has("review") && state.currentView === "review") {
    const review = state.activePage?.data as ReviewPage | null;
    const decisions = review?.decisionState;
    if (decisions && !shouldAcceptReviewDecisionInvalidation(
      Number(decisions.sourceIterationId ?? 0),
      Number(decisions.decisionRevision ?? 0),
      invalidation.reviewSourceIterationId,
      invalidation.reviewDecisionRevision)) {
      resources.delete("review");
    }
  }
  if (!resources.size) return;
  invalidateCurrentTransformResourceCache(resources, sequence);
  const plan = dashboardInvalidationPlan(resources, state.activePage?.route ?? null, state.currentView);
  if (plan.reloadStatus) ensureStatusResource().invalidate(sequence);
  if (plan.reloadActivePage) state.activePage?.invalidate(sequence);
  if (plan.reloadStatus || plan.reloadActivePage) {
    resourceRefreshRetryDelayMilliseconds = resourceRefreshDelayMilliseconds;
    scheduleResourceRefresh(resourceRefreshDelayMilliseconds, true);
  }
  if (plan.reloadProgressTargets) {
    pendingProgressTargetSequence = Math.max(pendingProgressTargetSequence ?? 0, sequence);
    // The Events resource reload owns combined target refreshes so detail requests cannot race it.
    if (!plan.reloadActivePage) {
      void reloadProgressTargetResources(sequence).then(refreshed => {
        if (refreshed
          && pendingProgressTargetSequence !== null
          && pendingProgressTargetSequence <= sequence) {
          pendingProgressTargetSequence = null;
        }
      });
    }
  }
  if (state.currentView === "progress"
    && resources.has("event-insights")
    && !plan.reloadActivePage) {
    refreshProgressEventInsights(sequence);
  }
  if (plan.refreshCatalog) void refreshWorkspaceList();
}

/** Reports whether a selected transform resource still needs a successful response. */
function hasStaleTransformResources(): boolean {
  return Boolean(state.statusResource?.needsRefresh || state.activePage?.needsRefresh);
}

/** Reloads every stale selected-transform resource through its shared sequence owner. */
async function refreshStaleTransformResources(): Promise<void> {
  const status = state.statusResource;
  const page = state.activePage;
  const refreshStatus = Boolean(status?.needsRefresh && !status.isLoading);
  const refreshPage = Boolean(page?.needsRefresh && !page.isLoading);
  if (refreshStatus && refreshPage) {
    const statusLoaded = await loadTransformStatus();
    if (statusLoaded && status === state.statusResource && page === state.activePage) {
      await loadActivePage();
    }
  }
  else {
    await Promise.all([
      refreshStatus ? loadTransformStatus() : Promise.resolve(true),
      refreshPage ? loadActivePage() : Promise.resolve(true),
    ]);
  }
  if (document.visibilityState !== "visible"
    || status !== state.statusResource
    || page !== state.activePage) return;
  const availableView = availableDashboardView(state.currentView);
  if (availableView !== state.currentView) {
    setView(availableView);
    return;
  }
  if (refreshStatus && !refreshPage && activePageModel()) {
    if (state.currentView === "progress") renderActivePageChrome();
    else renderActivePage();
  }
  if (hasStaleTransformResources()) {
    resourceRefreshRetryDelayMilliseconds = Math.min(
      maximumResourceRefreshDelayMilliseconds,
      Math.max(
        resourceRefreshDelayMilliseconds * 2,
        resourceRefreshRetryDelayMilliseconds * 2));
    scheduleResourceRefresh(resourceRefreshRetryDelayMilliseconds);
  }
  else {
    resourceRefreshRetryDelayMilliseconds = resourceRefreshDelayMilliseconds;
  }
}

/** Coalesces invalidations and bounded retries into one resource refresh timer. */
function scheduleResourceRefresh(
  delayMilliseconds = resourceRefreshDelayMilliseconds,
  replaceScheduled = false): void {
  if (resourceRefreshTimer !== null) {
    if (!replaceScheduled) return;
    window.clearTimeout(resourceRefreshTimer);
  }
  resourceRefreshTimer = window.setTimeout(() => {
    resourceRefreshTimer = null;
    if (document.visibilityState !== "visible") return;
    void refreshStaleTransformResources();
  }, delayMilliseconds);
}

/** Cancels the selected-transform refresh timer without clearing resource state. */
function cancelResourceRefresh(): void {
  if (resourceRefreshTimer !== null) window.clearTimeout(resourceRefreshTimer);
  resourceRefreshTimer = null;
  resourceRefreshRetryDelayMilliseconds = resourceRefreshDelayMilliseconds;
}

/** Opens the transform-scoped compact invalidation stream from one durable sequence. */
function startTransformStream(afterSequence = state.lastEventSequence): void {
  if (state.backendUnavailableReason) return;
  if (invalidationStream || document.visibilityState !== "visible" || !state.selectedTransformId) return;
  const query = new URLSearchParams({ after: String(Math.max(0, afterSequence)) });
  invalidationStream = new EventSource(`${scopedApiPath("stream")}?${query}`);
  invalidationStream.addEventListener("open", () => setConnection("live", "success"));
  invalidationStream.addEventListener("invalidate", event => {
    try {
      handleInvalidation(JSON.parse((event as MessageEvent).data) as TransformDashboardInvalidation);
    }
    catch (error) {
      console.warn("Ignored malformed dashboard invalidation.", error);
    }
  });
  invalidationStream.onerror = () => setConnection("reconnecting", "warning");
}

/** Stops invalidation delivery and scheduled retries without releasing resource data. */
function stopTransformStream(): void {
  invalidationStream?.close();
  invalidationStream = null;
  cancelResourceRefresh();
}

/** Stops and releases transform work before switching the selected transform. */
function stopTransformLifecycle(preserveActivePage = false): void {
  stopTransformStream();
  pendingProgressTargetSequence = null;
  if (state.currentView === "review") disposeReviewBulkViewport();
  abortDashboardWork(
    catalogRequest,
    state.statusResource,
    preserveActivePage ? null : state.activePage);
  catalogRequest = null;
  state.statusResource = null;
  navigationPageErrors.clear();
  navigationStatusUnavailable = false;
  if (!preserveActivePage) state.activePage = null;
  window.clearTimeout(state.eventFilterTimer);
  state.eventFilterTimer = null;
  window.clearTimeout(state.targetFilterTimer);
  state.targetFilterTimer = null;
}

/** Pauses transform work for a hidden document without releasing accepted page state. */
function pauseTransformLifecycle(): void {
  stopTransformStream();
  pauseProgressSupplementalRefreshes();
  pauseDashboardWork(catalogRequest, state.statusResource, state.activePage);
  catalogRequest = null;
  window.clearTimeout(state.eventFilterTimer);
  state.eventFilterTimer = null;
  window.clearTimeout(state.targetFilterTimer);
  state.targetFilterTimer = null;
  if (state.currentView === "review") stopReviewBulkViewport();
}

/** Returns the oldest sequence represented by the current status and page snapshots. */
function currentTransformSnapshotSequence(): number {
  return Math.min(
    state.statusResource?.lastEventSequence ?? 0,
    state.activePage?.lastEventSequence ?? 0);
}

/** Loads transform status and the active page before connecting the compact stream. */
async function resumeTransformLifecycle(refreshRetainedResources = false): Promise<void> {
  if (state.backendUnavailableReason) return;
  if (isGlobalDashboardView(state.currentView)) {
    if (document.visibilityState !== "visible") return;
    await loadActivePage();
    renderActivePage();
    return;
  }
  if (!state.selectedWorkspaceId || !state.selectedTransformId || document.visibilityState !== "visible") return;
  const streamWasStopped = invalidationStream === null;
  const status = ensureStatusResource();
  if (refreshRetainedResources && state.currentView === "progress") {
    clearCurrentTransformResourceCache([
      "status",
      "targets",
      "event-facets",
      "event-insights",
    ]);
    pendingProgressTargetSequence = Math.max(
      pendingProgressTargetSequence ?? 0,
      status.lastEventSequence,
      state.activePage?.lastEventSequence ?? 0);
  }
  if (refreshRetainedResources || !status.data) status.invalidate(status.lastEventSequence);
  if (refreshRetainedResources) {
    state.activePage?.invalidate(state.activePage.lastEventSequence);
  }
  if (status.needsRefresh && !await loadTransformStatus()) {
    if (status === state.statusResource) scheduleResourceRefresh(resourceRefreshRetryDelayMilliseconds);
    return;
  }
  if (status !== state.statusResource || (state.activePage && isGlobalDashboardView(state.activePage.key))) return;
  await loadActivePage();
  if (status !== state.statusResource || (state.activePage && isGlobalDashboardView(state.activePage.key))) return;
  const snapshotSequence = currentTransformSnapshotSequence();
  if (streamWasStopped) state.lastEventSequence = snapshotSequence;
  warmCurrentTransformResourceCache();
  startTransformStream(snapshotSequence);
  if (hasStaleTransformResources()) scheduleResourceRefresh(resourceRefreshRetryDelayMilliseconds);
  resumeProgressSupplementalRefreshes();
}

/** Refreshes retained resources before reconnecting after document suspension. */
async function resumePausedTransformLifecycle(): Promise<void> {
  if (document.visibilityState !== "visible") return;
  if (isGlobalDashboardView(state.currentView)) {
    resetProgressSupplementalRefreshes();
    state.activePage?.invalidate(state.activePage.lastEventSequence);
    await loadActivePage();
    return;
  }
  if (!state.selectedWorkspaceId || !state.selectedTransformId) {
    resetProgressSupplementalRefreshes();
    return;
  }
  await resumeTransformLifecycle(true);
  if (state.currentView === "review") resumeReviewBulkViewport();
}

/** Renders sidebar health in the active dashboard view. */
function renderSidebarHealth(connectionTone = "info", connectionLabel = null) {
  const button = document.querySelector<HTMLElement>(".dashboard-sidebar-health-button");
  if (!button) return;
  const health = state.dashboardHealth;
  const tone = sidebarHealthTone(health, connectionTone);
  button.classList.remove("success", "info", "warning", "error", "neutral");
  button.classList.add(tone);
  button.setAttribute("aria-label", sidebarHealthTitle(health, connectionLabel, tone));
  button.removeAttribute("title");
  button.dataset.tooltip = "Health";
  button.dataset.dashboardButtonTooltip = "";
  button.dataset.tooltipPlacement = state.userPreferences.horizontalNavigation ? "below" : "above";
  button.querySelector(".dashboard-sidebar-health-icon")
    ?.replaceChildren(icon("pulse", "dashboard-sidebar-health-svg"));
}

/** Provides the sidebar tone from connection and runtime health. */
function sidebarHealthTone(snapshot, connectionTone = "info") {
  const restartWarning = state.backendUnavailableReason && state.canvasRuntime?.restartReason && !canvasConnecting;
  if (state.backendUnavailableReason && !restartWarning) return canvasConnecting ? "info" : "error";
  if (catalogLoadError) return "error";
  const globalHealth = Boolean(snapshot?.rootDatabaseState);
  if (globalHealth && norm(snapshot?.rootDatabaseState) !== "readable") return "error";
  if (snapshot?.copilotCliReady === false) return "error";
  if (restartWarning || state.preferenceError || state.dashboardHealthError) return "warning";
  if (!globalHealth) {
    const connection = toneClass(connectionTone);
    if (connection !== "success") return connection;
  }
  return "success";
}

/** Provides the accessible sidebar health state without displaying a tooltip. */
function sidebarHealthTitle(snapshot, connectionLabel, tone) {
  const restartReason = !canvasConnecting && state.backendUnavailableReason ? state.canvasRuntime?.restartReason : null;
  if (state.backendUnavailableReason && !restartReason) return `Health: ${state.backendUnavailableReason}`;
  if (catalogLoadError) return "Health: Could not load transform list";
  if (snapshot?.rootDatabaseState && norm(snapshot.rootDatabaseState) !== "readable") return "Health: Compose database unavailable";
  if (snapshot?.copilotCliReady === false) return "Health: Copilot CLI unavailable";
  if (restartReason) return `Health: ${canvasRestartMessage(restartReason)}`;
  if (state.preferenceError) return "Health: Unable to load canvas preferences";
  if (state.dashboardHealthError) return "Health: Unable to load health information";
  return snapshot?.rootDatabaseState
  ? `Health: ${titleLabel(tone)}`
  : connectionLabel ? `Health: ${titleLabel(connectionLabel)}` : `Health: ${titleLabel(tone)}`;
}

/** Toggles select dropdown in the active page. */
async function toggleSelectDropdown(id) {
  const host = document.getElementById(id);
  if (host?.querySelector<HTMLButtonElement>("button")?.disabled) return;
  if (id === "dashboard-context-select") {
    if (state.currentView === "home" && homePage?.existingPickerOpen()) {
      homePage.closeExistingPicker();
      document.querySelector<HTMLButtonElement>("#dashboard-context-select > button")?.focus({ preventScroll: true });
      return;
    }
    await showDashboardContextPicker();
    return;
  }
  const menu = host?.querySelector<HTMLElement>(".dashboard-select-menu");
  if (!host || !menu) return;
  if (menu.hidden) {
    openSelectDropdown(id, "selected");
  }
  else {
    closeSelectDropdowns();
  }
}

/** Shares catalog rows, status counts, and action handling across picker shells. */
function dashboardContextPickerContent(
  options: DashboardContextOption[],
  onSelect: () => void) {
  const content = el("div", "dashboard-confirm-dialog-content dashboard-editor-content");
  const menu = dashboardContextMenu(
    "dashboard-context-picker-list",
    options,
    dashboardContextValue(state.selectedWorkspaceId, state.selectedTransformId),
    "No transforms");
  if (catalogLoadError) content.append(dashboardOverlayMessage(catalogLoadError, "error"));
  content.append(menu);
  const footer = el("div", "dashboard-confirm-dialog-actions dashboard-overlay-legend");
  footer.setAttribute("role", "group");
  footer.setAttribute("aria-label", "Transform and review status totals");
  const counts = new Map<string, { tone: string; count: number }>();
  for (const option of options) {
    const label = dashboardContextStatusLabel(option);
    const total = counts.get(label);
    if (total) total.count++;
    else counts.set(label, { tone: dashboardContextStatusTone(option), count: 1 });
  }
  for (const [label, total] of counts) {
    footer.append(el("span", `dashboard-overlay-legend-key ${total.tone}`, `${total.count} ${label}`));
  }
  menu.addEventListener("click", event => {
    const target = event.target instanceof Element ? event.target : null;
    const action = target?.closest<HTMLElement>("[data-dashboard-delete-group], [data-dashboard-delete-transform], [data-dashboard-select-name]");
    if (action && !action.matches(":disabled") && action.getAttribute("aria-disabled") !== "true") onSelect();
  }, { capture: true });
  return { content, footer, menu };
}

function dashboardContextPickerFocus(menu: HTMLElement, focusMode: string): HTMLElement | undefined {
  const rows = [...menu.querySelectorAll<HTMLElement>('[role="option"][aria-disabled="false"]')];
  return focusMode === "last" ? rows.at(-1)
    : rows.find(row => row.getAttribute("aria-selected") === "true") ?? rows[0];
}

/** Opens the shared grouped catalog without duplicating selection or deletion behavior. */
async function showDashboardContextPicker(focusMode = "selected"): Promise<void> {
  if (contextPickerOpening || contextPickerDialog) return;
  const initialButton = document.querySelector<HTMLButtonElement>("#dashboard-context-select > button");
  if (!initialButton || initialButton.disabled) return;
  const view = state.currentView;
  const page = view === "home" ? homePage : null;
  const selectionRevision = page?.selectionRevision();
  if (view === "home" && homePage?.existingPickerOpen()) {
    const menu = document.getElementById("dashboard-context-picker-list");
    if (menu) dashboardContextPickerFocus(menu, focusMode)?.focus();
    return;
  }
  contextPickerOpening = true;
  try {
    await refreshWorkspaceList();
    const button = document.querySelector<HTMLButtonElement>("#dashboard-context-select > button");
    if (!button || button.disabled || state.currentView !== view) return;
    if (page && (homePage !== page || page.selectionRevision() !== selectionRevision)) return;
    const options = dashboardContextOptions(state.workspaces, isIncompatibleTransform);
    const pickerLabel = "Select an existing transform or review";
    if (view === "home" && page) {
      const picker = el("div", "dashboard-confirm-dialog dashboard-confirm-dialog-divided dashboard-editor-dialog dashboard-home-form dashboard-context-picker");
      picker.setAttribute("role", "region");
      picker.setAttribute("aria-label", pickerLabel);
      const card = el("div", "dashboard-confirm-dialog-card");
      const { content, footer, menu } = dashboardContextPickerContent(options, () => page.closeExistingPicker());
      card.append(content, footer);
      picker.append(card);
      page.openExistingPicker(picker);
      dashboardContextPickerFocus(menu, focusMode)?.focus();
      return;
    }
    const { dialog, content, close } = createDashboardEditorDialog(pickerLabel, "list", false);
    dialog.id = "dashboard-context-dialog";
    dialog.classList.add("dashboard-context-dialog", "dashboard-context-picker");
    const picker = dashboardContextPickerContent(options, () => dialog.close("selected"));
    content.replaceWith(picker.content);
    dialog.querySelector(".dashboard-confirm-dialog-actions")!.replaceWith(picker.footer);
    close.setAttribute("aria-label", "Close transform picker");
    close.addEventListener("click", () => dialog.close("cancel"));
    dialog.addEventListener("click", event => {
      if (event.target !== dialog) return;
      const card = dialog.querySelector(".dashboard-confirm-dialog-card")!.getBoundingClientRect();
      if (event.clientX < card.left || event.clientX > card.right
        || event.clientY < card.top || event.clientY > card.bottom) dialog.close("cancel");
    });
    contextPickerDialog = dialog;
    button.setAttribute("aria-expanded", "true");
    const focus = dashboardContextPickerFocus(picker.menu, focusMode);
    await showDashboardDialog(dialog, {
      focus: focus ?? close,
      readResult: () => undefined,
      dispose: () => { contextPickerDialog = null; },
      onOpen: () => { focus?.scrollIntoView({ block: "nearest" }); },
    });
  }
  catch (error) {
    contextPickerDialog = null;
    showDashboardActionError("Couldn't open transform picker",
      dashboardActionErrorMessage(error, "The transform picker could not be opened."));
  }
  finally {
    contextPickerOpening = false;
    const button = document.querySelector<HTMLButtonElement>("#dashboard-context-select > button");
    if (view !== "home") {
      button?.setAttribute("aria-expanded", "false");
      if (!document.querySelector("dialog[open]")) button?.focus({ preventScroll: true });
    }
  }
}

/** Closes open dropdowns when scrolling outside the dropdown menu. */
function closeEventDropdownsOnOutsideScroll(event) {
  if (!document.querySelector(".dashboard-select.open .dashboard-select-menu:not([hidden])")) return;
  const target = event.target instanceof Element ? event.target : null;
  if (target?.closest(".dashboard-select.open .dashboard-select-menu:not([hidden])")) return;
  if (performance.now() < dashboardDropdownInternalScrollUntil) return;
  if (overlayScrollIsUserDriven(event.target) === false) return;
  closeSelectDropdowns();
}

/** Returns focus adjacent event option for the active App Controller view. */
function focusAdjacentEventOption(option, offset) {
  const options = [...option.parentElement.querySelectorAll(
    "[data-dashboard-filter-name], [data-dashboard-select-name], [data-dashboard-toggle-option]")];
  const index = options.indexOf(option);
  if (index < 0) return;
  options[(index + offset + options.length) % options.length]?.focus();
}

/** Updates view for the active dashboard view. */
function setView(view, params = new URLSearchParams(), updateHistory = true, loadPage = true) {
  if (!views.includes(view)) view = defaultDashboardView;
  const availableView = isGlobalDashboardView(state.currentView) && state.selectedTransformId && view !== "home"
    ? view
    : availableDashboardView(view);
  const redirected = availableView !== view;
  if (redirected) {
    view = availableView;
    params = new URLSearchParams();
  }
  const previousView = state.currentView;
  if (previousView !== view) contextPickerDialog?.close("cancel");
  if (previousView !== view) {
    const contextualOrigin = params.get("from");
    const opensContextualSubpage = contextualOrigin === previousView;
    const parentFrame = contextualNavigationStack.at(-1);
    const returnsToContextualParent = parentFrame?.view === view;
    if (opensContextualSubpage) {
      contextualNavigationStack.push(captureNavigationFrame(previousView));
    }
    else if (returnsToContextualParent) {
      pendingNavigationRestore = contextualNavigationStack.pop() ?? null;
    }
    else {
      clearContextualNavigation();
    }
    resetViewState(previousView);
    if (previousView === "evidence") disposeEvidenceContinuations(state.activePage);
    state.activePage?.dispose();
    state.activePage = null;
    if (isGlobalDashboardView(view)) {
      stopTransformStream();
      state.statusResource?.pause();
    }
  }
  if (view === "progress") {
    applyEventRouteParams(params);
    applyTargetRouteParams(params);
  }
  else if (view === "diff") applyDiffRouteParams(params);
  else if (view === "evidence") applyEvidenceRouteParams(params);
  else {
    state.evidenceSelectionKind = "ledger";
    state.evidencePattern = null;
    state.evidenceIssue = null;
    state.evidenceValidation = null;
  }
  state.currentView = view;
  if (previousView === "home" && view !== "home") {
    const selector = document.getElementById("dashboard-context-select");
    if (selector) document.querySelector(".dashboard-sidebar-action-buttons")?.append(selector);
  }
  for (const link of document.querySelectorAll<HTMLElement>("[data-view-link]")) {
    const active = link.dataset.viewLink === view;
    link.classList.toggle("active", active);
    if (active) link.setAttribute("aria-current", "page");
    else link.removeAttribute("aria-current");
  }
  for (const section of document.querySelectorAll(".view")) {
    const active = section.id === `view-${view}`;
    section.classList.toggle("active", active);
    if (active) {
      if (!section.childElementCount) section.innerHTML = viewTemplates.get(section.id) ?? "";
    }
    else {
      disposeDomTree(section);
      section.replaceChildren();
    }
  }
  if (view === "home" && !homePage?.element.isConnected) {
    homePage = createDashboardHome(async (workspaceId, transformId, destination) => {
      const page = homePage;
      await refreshWorkspaceList(true);
      if (homePage !== page) return;
      if (!dashboardCatalogTransform(workspaceId, transformId)) {
        throw new Error("The request was saved, but the dashboard could not load it. Retry to open it.");
      }
      window.location.hash = `#${destination}?${new URLSearchParams({ workspace: workspaceId, transform: transformId })}`;
    }, renderDashboardSelection, () => setView("health"), () => { void restartCanvasRuntime(); },
    !state.backendUnavailableReason);
    document.getElementById("view-home")?.replaceChildren(homePage.element);
  }
  else if (view !== "home") homePage = null;
  bindActiveViewControls();
  if (view === "progress") renderCachedProgressResources();
  if (view !== "home" && !activePageModel()) {
    renderActivePageLoading();
  }
  document.title = `compose - ${viewTitle(view)}`;
  if (previousView !== view) resetDiffSplit();
  updateInlineDetailLayout();
  if (!(canvasDashboard && state.backendUnavailableReason && !updateHistory)
    && (updateHistory || redirected || window.location.search || (view === "home" && window.location.hash))) syncCurrentRoute();
  lastHandledRouteUrl = window.location.href;
  renderDashboardSelection();
  if (canvasDashboard && state.backendUnavailableReason) {
    renderActivePageError(new Error(state.backendUnavailableReason));
  }
  if (loadPage && (state.selectedTransformId || isGlobalDashboardView(view)) && document.visibilityState === "visible") {
    if (isGlobalDashboardView(previousView) && !isGlobalDashboardView(view)) void resumeTransformLifecycle(true);
    else void loadActivePage(0, { replaceResource: previousView === view });
  }
}

/** Returns init theme for the active App Controller view. */
function initTheme() {
  applyDashboardTheme(resolveDashboardTheme(state.userPreferences.theme));
}

/** Updates connection for the active dashboard view. */
function setConnection(label, tone) {
  state.connectionLabel = label;
  state.connectionTone = tone;
  const node = document.getElementById("connection-state");
  if (node) {
    node.className = `live-state ${toneClass(tone)}`;
    node.replaceChildren(el("span", "dot"), document.createTextNode(label));
  }
  renderSidebarHealth(state.connectionTone, state.connectionLabel);
}

/** Updates inline detail layout after a dashboard state change. */
function updateInlineDetailLayout() {
  const activeWorkbench = document.querySelector<HTMLElement>(
    "#view-progress.active .layout-2, #view-progress.active .event-workbench, #view-evidence.active .evidence-workbench, #view-diff.active #diff-view",
  );
  const width = activeWorkbench?.getBoundingClientRect().width ?? window.innerWidth;
  return setInlineDetailContainerMatch(width < inlineDetailContainerThreshold);
}

/** Returns rerender inline detail view for the active App Controller view. */
function rerenderInlineDetailView() {
  if (state.currentView === "progress") renderProgress(activeEventPage());
  if (state.currentView === "evidence") renderEvidence(activePageModel());
  if (state.currentView === "diff") renderDiff(activeChangesModel());
}

/** Returns view title for the active App Controller view. */
function viewTitle(view) {
  return view === "diff" ? "changes" : view;
}

/** Binds active-page controls and shared restored-DOM enhancements. */
function bindActiveViewControls(): void {
  bindActivePageControls(state.currentView);
  renderStaticIcons();
  installInfoTooltips();
}

for (const link of document.querySelectorAll<HTMLElement>("[data-view-link]")) {
  link.addEventListener("click", event => {
    event.preventDefault();
    if (link.dataset.viewLink === "home") clearDashboardTransformSelection(null);
    else setView(link.dataset.viewLink);
  });
}

/** Restores selection and view after hash navigation or browser history traversal. */
function handleDashboardRouteChange(event: Event): void {
  const requestedUrl = window.location.href;
  if (event.type === "hashchange" && requestedUrl === lastHandledRouteUrl) return;
  lastHandledRouteUrl = requestedUrl;
  const route = parseHashRoute();
  if (state.backendUnavailableReason) {
    if (isGlobalDashboardView(route.view)) setView(route.view, route.params, false, false);
    return;
  }
  const workspaceId = route.params.get("workspace");
  const transformId = route.params.get("transform");
  if (workspaceId !== state.selectedWorkspaceId || transformId !== state.selectedTransformId) {
    void (async () => {
      try {
        const hasDestination = () => state.workspaces.some(entry =>
          entry.workspace?.workspaceId === workspaceId
          && entry.transforms?.some(transform => transform.id === transformId));
        if (workspaceId && transformId && !hasDestination()) {
          await refreshWorkspaceList(true);
          if (window.location.href !== requestedUrl) return;
          if (!hasDestination()) throw new Error("Could not load the selected transform. Refresh the dashboard to try again.");
        }
        await selectDashboardTransform(workspaceId, transformId, { updateHistory: false, route });
        if (window.location.href === requestedUrl) {
          setView(route.view, route.params, false);
        }
      }
      catch (error) {
        if (window.location.href === requestedUrl) renderActivePageError(error);
      }
    })();
    return;
  }
  setView(route.view, route.params, false);
}
window.addEventListener("hashchange", handleDashboardRouteChange);
window.addEventListener("popstate", handleDashboardRouteChange);
document.addEventListener(dashboardBackendUnavailableEventName, event => {
  applyCanvasConnection({
    state: "unavailable",
    error: { code: "compose_backend_unavailable", message: (event as CustomEvent<string>).detail },
  });
});
document.addEventListener(dashboardPreferencesStatusEventName, () => {
  applyDashboardTheme(resolveDashboardTheme(state.userPreferences.theme));
  applyDashboardNavigationLayout(state.userPreferences.horizontalNavigation);
  renderBackendAvailability();
  renderSidebarHealth(state.connectionTone, state.connectionLabel);
  if (state.currentView === "health") {
    renderHealth(state.backendUnavailableReason ? null : state.dashboardHealth, catalogLoadError);
    if (state.backendUnavailableReason || state.dashboardHealthError) {
      renderUnavailableDashboardControls("health", "Disabled while data is unavailable");
    }
  }
});
if (canvasDashboard) {
  const runtimeEvents = new EventSource("/api/canvas/runtime-events");
  runtimeEvents.onmessage = event => {
    try {
      const update = JSON.parse(event.data) as CanvasBackendConnection;
      canvasRuntimeRevision++;
      const recovering = state.backendUnavailableReason !== null;
      applyCanvasConnection(update);
      if (update.state === "ready" && recovering) void refreshDashboardHealth(true);
      if (state.currentView === "health") renderHealth(state.backendUnavailableReason ? null : state.dashboardHealth, catalogLoadError);
    }
    catch (error) { console.warn("Invalid Compose runtime status event.", error); }
  };
  runtimeEvents.onerror = () => {
    console.warn("The Compose runtime status stream was interrupted; it will reconnect.");
  };
  window.addEventListener("pagehide", () => runtimeEvents.close(), { once: true });
}
window.addEventListener("resize", () => requestAnimationFrame(updateContractLayout));
document.addEventListener("visibilitychange", () => {
  if (document.visibilityState !== "visible") {
    stopDashboardHealthRefresh();
    pauseTransformLifecycle();
    setConnection("paused", "info");
    return;
  }
  scheduleDashboardHealthRefresh();
  if (canvasDashboard) {
    void refreshDashboardHealth().then(() => {
      if (!state.backendUnavailableReason) return resumePausedTransformLifecycle();
    });
    return;
  }
  void (async () => {
    if (shouldRefreshCatalogOnVisibility(document.visibilityState)) await refreshWorkspaceList();
    if (state.currentView !== "health") await loadDashboardHealth();
    await resumePausedTransformLifecycle();
  })();
});
inlineDetailMediaQuery.addEventListener("change", () => {
  resetDiffSplit();
  refreshInlineDetailLayoutClass();
  rerenderInlineDetailView();
});
window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => {
  if (state.userPreferences.theme === "system") applyDashboardTheme(preferredDashboardTheme());
});
window.addEventListener("storage", event => {
  if (event.key === null || event.key.startsWith(reviewAttentionStoragePrefix)) renderDashboardNavigation();
});
document.getElementById("dashboard-create-transform")?.addEventListener("click", event => {
  if (event.currentTarget instanceof HTMLButtonElement) void createDashboardTransform(event.currentTarget);
});
document.getElementById("dashboard-start-review")?.addEventListener("click", event => {
  if (event.currentTarget instanceof HTMLButtonElement) void startDashboardReview(event.currentTarget);
});
document.getElementById("dashboard-settings")?.addEventListener("click", event => {
  if (event.currentTarget instanceof HTMLButtonElement) void openDashboardSettings(event.currentTarget);
});
document.addEventListener(contractEditEventName, () => { void editDashboardTransform(); });
document.addEventListener(contractRunEventName, () => { void runDashboardTransform(); });
document.addEventListener(reviewContractCreatedEventName, () => { void refreshWorkspaceList(true); });
document.addEventListener(
  healthDatabaseRebuildEventName,
  event => void rebuildDashboardDatabase((event as CustomEvent<string>).detail));
document.addEventListener(healthComposeCliRestartEventName, () => {
  if (!canvasDashboard) return;
  setView("home", new URLSearchParams(), true, false);
  void restartCanvasRuntime();
});

document.addEventListener("click", event => {
  const target = event.target instanceof Element ? event.target : null;
  const toggle = target?.closest<HTMLElement>("[data-dashboard-select-toggle]");
  if (toggle) {
    void toggleSelectDropdown(toggle.dataset.dashboardSelectToggle);
    return;
  }
  const option = target?.closest<HTMLElement>("[data-dashboard-filter-name]");
  if (option) {
    setDashboardFilter(option.dataset.dashboardFilterName ?? "", option.dataset.dashboardFilterValue ?? "");
    closeSelectDropdowns();
    return;
  }
  const deleteGroupButton =
    target?.closest<HTMLButtonElement>("[data-dashboard-delete-group]");
  if (deleteGroupButton) {
    event.preventDefault();
    event.stopPropagation();
    if (!deleteGroupButton.disabled) {
      void deleteDashboardTransformGroup(deleteGroupButton.dataset.dashboardDeleteGroup ?? "");
    }
    return;
  }
  const deleteButton = target?.closest<HTMLButtonElement>("[data-dashboard-delete-transform]");
  if (deleteButton) {
    event.preventDefault();
    event.stopPropagation();
    void deleteDashboardTransform(
      deleteButton.dataset.dashboardDeleteWorkspace,
      deleteButton.dataset.dashboardDeleteTransform,
      deleteButton.dataset.dashboardDeleteLabel);
    return;
  }
  const dashboardOption = target?.closest<HTMLElement>("[data-dashboard-select-name]");
  if (dashboardOption) {
    if (dashboardOption.getAttribute("aria-disabled") === "true") return;
    selectDashboardContext(dashboardOption.dataset.dashboardSelectName, dashboardOption.dataset.dashboardSelectValue);
    closeSelectDropdowns();
    return;
  }
  if (!target?.closest(".dashboard-select")) closeSelectDropdowns();
});
document.addEventListener("scroll", closeEventDropdownsOnOutsideScroll, { capture: true, passive: true });
document.addEventListener("keydown", event => {
  const target = event.target instanceof Element ? event.target : null;
  const toggle = target?.closest<HTMLElement>("[data-dashboard-select-toggle]");
  const option = target?.closest<HTMLElement>(
    "[data-dashboard-filter-name], [data-dashboard-select-name], [data-dashboard-toggle-option]");
  if (event.key === "Escape") {
    if (state.currentView === "home" && homePage?.existingPickerOpen() && !document.querySelector("dialog[open]")) {
      homePage.closeExistingPicker();
      document.querySelector<HTMLButtonElement>("#dashboard-context-select > button")?.focus({ preventScroll: true });
      return;
    }
    if (state.currentView === "evidence" && state.evidenceSelectionKind !== "ledger") {
      closeEvidenceSelection();
      return;
    }
    closeSelectDropdowns();
    toggle?.focus();
    return;
  }
  if (toggle && (event.key === "ArrowDown" || event.key === "ArrowUp")) {
    event.preventDefault();
    if (toggle.matches(":disabled")) return;
    if (toggle.dataset.dashboardSelectToggle === "dashboard-context-select") {
      void showDashboardContextPicker(event.key === "ArrowUp" ? "last" : "selected");
      return;
    }
    openSelectDropdown(toggle.dataset.dashboardSelectToggle, event.key === "ArrowUp" ? "last" : "selected");
    return;
  }
  if (target?.closest(".dashboard-context-delete")) return;
  if (option && (event.key === "Enter" || event.key === " ")) {
    event.preventDefault();
    option.click();
    return;
  }
  if (!option || !["ArrowDown", "ArrowUp"].includes(event.key)) return;
  event.preventDefault();
  focusAdjacentEventOption(option, event.key === "ArrowDown" ? 1 : -1);
});
/** Starts the dashboard shell and its first active page. */
export async function startDashboard(): Promise<void> {
  try {
    initTheme();
    state.userPreferences.horizontalNavigation = document.body.dataset.dashboardHorizontalNavigation === "true";
    applyDashboardNavigationLayout(state.userPreferences.horizontalNavigation);
    installOverlayScrollbars();
    installDashboardPanelHeadCollapse(resetDashboardPanel);
    installResponsiveControlBars();
    const route = parseHashRoute();
    const requestedUrl = window.location.href;
    setView(canvasDashboard && route.view === "health" ? "health" : defaultDashboardView, new URLSearchParams(), false, false);
    renderInitialDashboardShell();
    const initialUrl = window.location.href;
    const initialHome = homePage;
    const initialHomeRevision = initialHome?.selectionRevision();
    if (canvasDashboard) {
      completeCanvasStartup = async () => {
        await Promise.all([refreshWorkspaceList(), loadDashboardUserPreferences(), loadDashboardHealth()]);
        if (state.backendUnavailableReason) throw new Error(state.backendUnavailableReason);
        applyDashboardTheme(resolveDashboardTheme(state.userPreferences.theme));
        applyDashboardNavigationLayout(state.userPreferences.horizontalNavigation);
        if (window.location.href === requestedUrl
          && homePage === initialHome
          && homePage?.selectionRevision() === initialHomeRevision) {
          if (route.view !== "home") {
            if (catalogLoadError) throw new Error(catalogLoadError);
            await selectDashboardTransform(route.params.get("workspace"), route.params.get("transform"), { updateHistory: false, route });
          }
          syncCurrentRoute();
        }
        else if (state.currentView === "health") await loadActivePage();
      };
      renderBackendAvailability();
      void refreshCanvasConnection();
      scheduleDashboardHealthRefresh();
      return;
    }
    initialHome?.setAwaitingInitialRoute(route.view !== "home");
    if (state.currentView !== "health") void loadDashboardHealth();
    await Promise.all([
      refreshWorkspaceList().catch(() => {}),
      loadDashboardUserPreferences(),
    ]);
    applyDashboardTheme(resolveDashboardTheme(state.userPreferences.theme));
    applyDashboardNavigationLayout(state.userPreferences.horizontalNavigation);
    if (route.view !== "home"
      && window.location.href === initialUrl
      && homePage === initialHome
      && homePage?.selectionRevision() === initialHomeRevision) {
      await selectDashboardTransform(route.params.get("workspace"), route.params.get("transform"), { updateHistory: false, route });
    }
    syncCurrentRoute();
    homePage?.setAwaitingInitialRoute(false);
    scheduleDashboardHealthRefresh();
  }
  catch (error) {
    homePage?.setAwaitingInitialRoute(false);
    setConnection("disconnected", "error");
    renderActivePageError(error);
  }
}
