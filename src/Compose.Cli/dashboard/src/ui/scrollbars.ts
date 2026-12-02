////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/scrollbars.ts
//
//  Abstract:
//      Auto-hiding overlay scrollbars for dashboard scroll surfaces.
//

import { dashboardDomWillReplaceEvent,el } from "./dom";

/** Identifies which axis an overlay scrollbar controls. */
type ScrollbarDirection = "horizontal" | "vertical";

/** Tracks an in-progress pointer drag on an overlay scrollbar thumb. */
interface ScrollbarDrag {
  pointerId: number;
  pointerStart: number;
  scrollStart: number;
}

/** Fixed-position track and thumb state for one scroll axis. */
interface OverlayScrollbar {
  direction: ScrollbarDirection;
  track: HTMLDivElement;
  thumb: HTMLDivElement;
  hideTimer: number | null;
  held: boolean;
  drag: ScrollbarDrag | null;
  trackLength: number;
  thumbLength: number;
  maxScroll: number;
}

/** A native scroll host managed by both overlay scrollbar axes. */
interface OverlayScrollHost {
  host: HTMLElement;
  horizontal: OverlayScrollbar;
  vertical: OverlayScrollbar;
  horizontalEnabled: boolean;
  verticalEnabled: boolean;
  lastScrollLeft: number;
  lastScrollTop: number;
  onScroll: () => void;
  onScrollEnd: () => void;
}

/** Scroll position retained for a host whose own subtree was unaffected by a DOM mutation. */
interface ExternalMutationScrollAnchor {
  bottomPinned: boolean;
  left: number;
  rightPinned: boolean;
  top: number;
}

/** Explicit offset retained while one managed host changes its own layout. */
interface InternalMutationScrollAnchor {
  frame: number;
  left: number;
  top: number;
}

/** Context controlling whether retention owns the initiating interaction. */
export interface ScrollHostPositionRetentionOptions {
  interaction?: boolean;
}

/** Measured fixed-position geometry for one overlay scrollbar axis. */
interface ScrollbarLayout {
  visible: boolean;
  left: number;
  top: number;
  width: number;
  height: number;
  trackLength: number;
  thumbLength: number;
  thumbOffset: number;
  maxScroll: number;
}

/** Measured layout for both axes of one scroll host, ready to apply. */
interface HostLayout {
  controller: OverlayScrollHost;
  horizontal: ScrollbarLayout;
  vertical: ScrollbarLayout;
}

/** Selector for scroll surfaces managed by the overlay scrollbars; keep aligned with dashboard CSS. */
const overlayScrollbarHostSelector = [
  ".main",
  ".dashboard-sidebar:has(> .dashboard-sidebar-actions) > .nav-list",
  ".dashboard-header-navigation",
  ".contract-goal",
  ".diff-hunk",
  ".diff-side-by-side-pane",
  ".table-wrap",
  ".changes-tree",
  "#target-tabs",
  ".diff-panel",
  ".dashboard-select-menu",
  ".dashboard-status-row-detail-content",
  ".dashboard-json",
  ".command-viewer-output",
  ".diff-body",
  ".dashboard-confirm-dialog-content",
  ".dashboard-content-preview",
  ".dashboard-picker-entries",
  ".iteration-guidance-textarea",
].join(",");

/** Pixel thickness of one overlay scrollbar track. */
const scrollbarSize = 10;
/** Pixel gap between an overlay track and the host's edge. */
const scrollbarInset = 2;
/** Smallest pixel length an overlay thumb can shrink to. */
const minimumThumbLength = 24;
/** Milliseconds of scroll inactivity before an overlay axis auto-hides. */
const hideDelayMilliseconds = 900;
/** Computed overflow values that make an axis natively scrollable. */
const scrollableOverflowValues = new Set(["auto", "overlay", "scroll"]);
/** Pixel tolerance used to retain an edge-pinned host after external layout changes. */
const scrollAnchorEdgeTolerance = 2;
/** Active overlay scrollbar controllers keyed by their native scroll host. */
const controllers = new Map<HTMLElement, OverlayScrollHost>();
/** Hosts currently observed for size and overflow changes. */
const observedHosts = new Set<HTMLElement>();
/** Pre-layout offsets for hosts unaffected by the current external mutation batch. */
const externalMutationScrollAnchors = new Map<HTMLElement, ExternalMutationScrollAnchor>();
/** Offsets explicitly retained for one internal mutation cycle. */
const internalMutationScrollAnchors = new Map<HTMLElement, InternalMutationScrollAnchor>();
/** Scroll hosts currently moving from direct user input or its native momentum. */
const userScrollingHosts = new Set<HTMLElement>();
/** Direct input waiting to produce its first native scroll event. */
const userScrollIntentHosts = new Set<HTMLElement>();
/** One-frame expiry for input that reached an edge without producing a scroll event. */
const userScrollIntentFrames = new Map<HTMLElement, number>();
/** Watches observed hosts for size changes that affect scrollbar geometry. */
let resizeObserver: ResizeObserver | null = null;
/** Watches the document for DOM changes that may reveal or remove scroll hosts. */
let mutationObserver: MutationObserver | null = null;
/** Pending animation frame for host discovery, or null if none is scheduled. */
let discoveryFrame: number | null = null;
/** Pending animation frame for geometry layout, or null if none is scheduled. */
let layoutFrame: number | null = null;

/** Installs overlay scrollbar discovery and layout for the dashboard document. */
export function installOverlayScrollbars(): void {
  if (mutationObserver) return;
  resizeObserver = new ResizeObserver(scheduleDiscovery);
  mutationObserver = new MutationObserver(records => {
    captureExternalMutationScrollAnchors(records);
    if (records.every(isOverlayScrollbarMutation)) return;
    scheduleDiscovery();
  });
  mutationObserver.observe(document.body, {
    attributes: true,
    attributeFilter: ["class", "hidden", "open"],
    childList: true,
    subtree: true,
  });
  window.addEventListener("resize", scheduleDiscovery, { passive: true });
  document.addEventListener("scroll", scheduleLayout, { capture: true, passive: true });
  document.addEventListener("wheel", cancelMutationScrollAnchorsForEvent, { capture: true, passive: true });
  document.addEventListener("touchstart", cancelMutationScrollAnchorsForEvent, { capture: true, passive: true });
  document.addEventListener("touchmove", cancelMutationScrollAnchorsForEvent, { capture: true, passive: true });
  document.addEventListener("pointerdown", cancelMutationScrollAnchorsForEvent, { capture: true, passive: true });
  document.addEventListener(dashboardDomWillReplaceEvent, capturePreReplacementScrollAnchors);
  window.addEventListener("keydown", cancelMutationScrollAnchorsForKeyboard, { capture: true });
  refreshHosts();
}

/** Refreshes overlay scrollbar discovery after dynamic layout changes. */
export function refreshOverlayScrollbars(): void {
  scheduleDiscovery();
}

/** Reports user intent for one managed overlay scroll host, or null for an unmanaged target. */
export function overlayScrollIsUserDriven(target: EventTarget | null): boolean | null {
  if (!(target instanceof HTMLElement) || !controllers.has(target)) return null;
  return userScrollingHosts.has(target) || userScrollIntentHosts.has(target);
}

/** Retains one managed host's offset through its next internal mutation cycle. */
export function retainScrollHostPosition(
  host: HTMLElement,
  options: ScrollHostPositionRetentionOptions = {}): void {
  const controller = controllers.get(host);
  if (!controller) return;
  if (!options.interaction
    && (userScrollingHosts.has(host) || userScrollIntentHosts.has(host))) {
    return;
  }
  clearInternalMutationScrollAnchor(host);
  externalMutationScrollAnchors.delete(host);
  if (options.interaction) {
    clearUserScrollIntent(host);
    userScrollingHosts.delete(host);
  }
  const anchor: InternalMutationScrollAnchor = {
    frame: 0,
    left: host.scrollLeft,
    top: host.scrollTop,
  };
  internalMutationScrollAnchors.set(host, anchor);
  anchor.frame = requestAnimationFrame(() => {
    anchor.frame = requestAnimationFrame(() => {
      if (internalMutationScrollAnchors.get(host) !== anchor) return;
      restoreInternalMutationScrollAnchor(controller);
      clearInternalMutationScrollAnchor(host);
    });
  });
}

/** Returns whether a mutation was produced only by the overlay scrollbar implementation. */
function isOverlayScrollbarMutation(record: MutationRecord): boolean {
  if (record.target instanceof Element && record.target.closest(".dashboard-overlay-scrollbar")) return true;
  if (record.type !== "childList") return false;
  return [...record.addedNodes, ...record.removedNodes].every(node =>
    node instanceof Element && node.classList.contains("dashboard-overlay-scrollbar"));
}

/** Captures scroll hosts that WebKit may otherwise move after an unrelated child-list mutation. */
function captureExternalMutationScrollAnchors(records: MutationRecord[]): void {
  if (!records.some(record => record.type === "childList")) return;
  captureExternalScrollAnchors(host =>
    records.some(record => mutationAffectsScrollHost(record, host)));
}

/** Captures unaffected scroll hosts before a shared renderer performs the DOM replacement. */
function capturePreReplacementScrollAnchors(event: Event): void {
  const target = event instanceof CustomEvent ? event.detail : null;
  if (!(target instanceof Element)) return;
  captureExternalScrollAnchors(host =>
    target === host || host.contains(target) || target.contains(host));
}

/** Captures current offsets for scroll hosts outside one impending or observed mutation. */
function captureExternalScrollAnchors(affectsHost: (host: HTMLElement) => boolean): void {
  for (const controller of controllers.values()) {
    const { host } = controller;
    const affected = affectsHost(host);
    if (affected) {
      externalMutationScrollAnchors.delete(host);
      continue;
    }
    if (!host.isConnected
      || externalMutationScrollAnchors.has(host)
      || userScrollingHosts.has(host)
      || controller.horizontal.drag
      || controller.vertical.drag) {
      continue;
    }
    const maxLeft = Math.max(0, host.scrollWidth - host.clientWidth);
    const maxTop = Math.max(0, host.scrollHeight - host.clientHeight);
    if (host.scrollLeft <= 0 && host.scrollTop <= 0) continue;
    externalMutationScrollAnchors.set(host, {
      bottomPinned: maxTop > 0 && maxTop - host.scrollTop <= scrollAnchorEdgeTolerance,
      left: host.scrollLeft,
      rightPinned: maxLeft > 0 && maxLeft - host.scrollLeft <= scrollAnchorEdgeTolerance,
      top: host.scrollTop,
    });
  }
}

/** Returns whether one mutation changed the scroll host or moved an ancestor containing it. */
function mutationAffectsScrollHost(record: MutationRecord, host: HTMLElement): boolean {
  if (record.type !== "childList") return false;
  if (record.target === host || host.contains(record.target)) return true;
  return [...record.addedNodes, ...record.removedNodes].some(node =>
    node === host || (node instanceof Element && node.contains(host)));
}

/** Cancels pending anchoring when the user starts manipulating the affected scroll host. */
function cancelMutationScrollAnchorsForEvent(event: Event): void {
  const target = event.target instanceof Node ? event.target : null;
  if (!target) return;
  for (const controller of controllers.values()) {
    const { host } = controller;
    const ownsTarget = host.contains(target)
      || controller?.horizontal.track.contains(target)
      || controller?.vertical.track.contains(target);
    if (!ownsTarget) continue;
    externalMutationScrollAnchors.delete(host);
    clearInternalMutationScrollAnchor(host);
    const scrollInput = event.type === "wheel"
      || event.type === "touchstart"
      || event.type === "touchmove"
      || !host.contains(target);
    if (scrollInput) markUserScrollIntent(host);
    else {
      clearUserScrollIntent(host);
      userScrollingHosts.delete(host);
    }
  }
}

/** Cancels pending anchoring when keyboard input belongs to an affected scroll host. */
function cancelMutationScrollAnchorsForKeyboard(event: KeyboardEvent): void {
  const active = document.activeElement;
  if (!(active instanceof Node)) return;
  for (const { host } of controllers.values()) {
    if (!host.contains(active)) continue;
    externalMutationScrollAnchors.delete(host);
    clearInternalMutationScrollAnchor(host);
    if (["ArrowUp", "ArrowDown", "PageUp", "PageDown", "Home", "End", " "].includes(event.key)) {
      markUserScrollIntent(host);
    }
  }
}

/** Associates direct input with a native scroll only when movement follows in the same frame. */
function markUserScrollIntent(host: HTMLElement): void {
  clearUserScrollIntent(host);
  userScrollIntentHosts.add(host);
  userScrollIntentFrames.set(host, requestAnimationFrame(() => {
    userScrollIntentFrames.delete(host);
    if (!userScrollingHosts.has(host)) userScrollIntentHosts.delete(host);
  }));
}

/** Clears pending direct-scroll intent and its frame expiry. */
function clearUserScrollIntent(host: HTMLElement): void {
  userScrollIntentHosts.delete(host);
  const frame = userScrollIntentFrames.get(host);
  if (frame !== undefined) cancelAnimationFrame(frame);
  userScrollIntentFrames.delete(host);
}

/** Schedules discovery after renderers add, remove, or reveal scroll surfaces. */
function scheduleDiscovery(): void {
  if (discoveryFrame !== null) return;
  discoveryFrame = requestAnimationFrame(() => {
    discoveryFrame = null;
    refreshHosts();
  });
}

/** Schedules geometry synchronization without rescanning dashboard content. */
function scheduleLayout(): void {
  if (layoutFrame !== null) return;
  layoutFrame = requestAnimationFrame(() => {
    layoutFrame = null;
    layoutControllers();
  });
}

/** Synchronizes managed hosts with the current dashboard DOM. */
function refreshHosts(): void {
  const hosts = new Set(document.querySelectorAll<HTMLElement>(overlayScrollbarHostSelector));
  for (const host of observedHosts) {
    if (hosts.has(host)) continue;
    const controller = controllers.get(host);
    if (controller) {
      destroyController(controller);
      controllers.delete(host);
    }
    resizeObserver?.unobserve(host);
    host.classList.remove("dashboard-overlay-scroll-host");
    observedHosts.delete(host);
  }
  for (const host of hosts) {
    if (!observedHosts.has(host)) {
      observedHosts.add(host);
      host.classList.add("dashboard-overlay-scroll-host");
      resizeObserver?.observe(host);
    }
    const owner = overlayScrollbarOwner(host);
    for (const scrollbar of [controllers.get(host)?.horizontal, controllers.get(host)?.vertical]) {
      if (scrollbar && scrollbar.track.parentElement !== owner) owner.append(scrollbar.track);
    }
    const axes = scrollableAxes(host);
    const controller = controllers.get(host);
    if (!axes.horizontal && !axes.vertical) {
      if (controller) {
        destroyController(controller);
        controllers.delete(host);
      }
      continue;
    }
    if (controller) {
      controller.horizontalEnabled = axes.horizontal;
      controller.verticalEnabled = axes.vertical;
    }
    else {
      controllers.set(host, createController(host, axes.horizontal, axes.vertical));
    }
  }
  layoutControllers();
}

/** Creates both overlay axes for one native scroll host. */
function createController(host: HTMLElement, horizontalEnabled: boolean, verticalEnabled: boolean): OverlayScrollHost {
  let controller: OverlayScrollHost;
  const horizontal = createScrollbar(host, "horizontal");
  const vertical = createScrollbar(host, "vertical");
  const onScroll = () => handleHostScroll(controller);
  const onScrollEnd = () => {
    userScrollingHosts.delete(host);
    clearUserScrollIntent(host);
  };
  controller = {
    host,
    horizontal,
    vertical,
    horizontalEnabled,
    verticalEnabled,
    lastScrollLeft: host.scrollLeft,
    lastScrollTop: host.scrollTop,
    onScroll,
    onScrollEnd,
  };
  host.addEventListener("scroll", controller.onScroll, { passive: true });
  host.addEventListener("scrollend", controller.onScrollEnd, { passive: true });
  return controller;
}

/** Creates one fixed-position overlay scrollbar axis. */
function createScrollbar(host: HTMLElement, direction: ScrollbarDirection): OverlayScrollbar {
  const track = el("div", `dashboard-overlay-scrollbar dashboard-overlay-scrollbar-${direction}`);
  const thumb = el("div", "dashboard-overlay-scrollbar-thumb");
  const scrollbar: OverlayScrollbar = {
    direction,
    track,
    thumb,
    hideTimer: null,
    held: false,
    drag: null,
    trackLength: 0,
    thumbLength: 0,
    maxScroll: 0,
  };
  track.hidden = true;
  track.setAttribute("aria-hidden", "true");
  track.append(thumb);
  overlayScrollbarOwner(host).append(track);
  thumb.addEventListener("pointerenter", () => holdScrollbar(scrollbar));
  thumb.addEventListener("pointerleave", () => releaseScrollbar(scrollbar));
  thumb.addEventListener("pointerdown", event => beginScrollbarPointer(host, scrollbar, event));
  thumb.addEventListener("pointermove", event => moveScrollbarPointer(host, scrollbar, event));
  thumb.addEventListener("pointerup", event => endScrollbarPointer(scrollbar, event));
  thumb.addEventListener("pointercancel", event => endScrollbarPointer(scrollbar, event));
  thumb.addEventListener("wheel", event => forwardScrollbarWheel(host, event), { passive: false });
  return scrollbar;
}

/** Returns the top-layer owner for one overlay scrollbar track. */
function overlayScrollbarOwner(host: HTMLElement): HTMLElement {
  return host.closest<HTMLElement>("dialog[open], [popover]:popover-open") ?? document.body;
}

/** Releases listeners and fixed overlay nodes for a removed scroll host. */
function destroyController(controller: OverlayScrollHost): void {
  controller.host.removeEventListener("scroll", controller.onScroll);
  controller.host.removeEventListener("scrollend", controller.onScrollEnd);
  userScrollingHosts.delete(controller.host);
  clearUserScrollIntent(controller.host);
  externalMutationScrollAnchors.delete(controller.host);
  clearInternalMutationScrollAnchor(controller.host);
  for (const scrollbar of [controller.horizontal, controller.vertical]) {
    clearScrollbarHideTimer(scrollbar);
    scrollbar.track.remove();
  }
}

/** Shows only axes that moved during native scrolling. */
function handleHostScroll(controller: OverlayScrollHost): void {
  const { host } = controller;
  if (userScrollingHosts.has(host) || userScrollIntentHosts.has(host)) {
    userScrollingHosts.add(host);
    clearUserScrollIntent(host);
    externalMutationScrollAnchors.delete(host);
    clearInternalMutationScrollAnchor(host);
  }
  if (restoreInternalMutationScrollAnchor(controller)) {
    scheduleLayout();
    return;
  }
  if (restoreExternalMutationScrollAnchor(controller)) {
    scheduleLayout();
    return;
  }
  if (controller.horizontalEnabled && Math.abs(host.scrollLeft - controller.lastScrollLeft) > .5) {
    revealScrollbar(controller.horizontal);
  }
  if (controller.verticalEnabled && Math.abs(host.scrollTop - controller.lastScrollTop) > .5) {
    revealScrollbar(controller.vertical);
  }
  controller.lastScrollLeft = host.scrollLeft;
  controller.lastScrollTop = host.scrollTop;
  scheduleLayout();
}

/** Rejects WebKit correction for a host intentionally mutating its own content. */
function restoreInternalMutationScrollAnchor(controller: OverlayScrollHost): boolean {
  const { host } = controller;
  const anchor = internalMutationScrollAnchors.get(host);
  if (!anchor || userScrollingHosts.has(host)) return false;
  const maxLeft = Math.max(0, host.scrollWidth - host.clientWidth);
  const maxTop = Math.max(0, host.scrollHeight - host.clientHeight);
  const left = Math.min(anchor.left, maxLeft);
  const top = Math.min(anchor.top, maxTop);
  if (host.scrollLeft === left && host.scrollTop === top) return false;
  if (host.scrollLeft !== left) host.scrollLeft = left;
  if (host.scrollTop !== top) host.scrollTop = top;
  controller.lastScrollLeft = host.scrollLeft;
  controller.lastScrollTop = host.scrollTop;
  return true;
}

/** Clears one explicit mutation anchor and its pending expiry frame. */
function clearInternalMutationScrollAnchor(host: HTMLElement): void {
  const anchor = internalMutationScrollAnchors.get(host);
  if (!anchor) return;
  if (anchor.frame) cancelAnimationFrame(anchor.frame);
  internalMutationScrollAnchors.delete(host);
}

/** Rejects a native mutation-driven scroll until WebKit reports the retained offset as stable. */
function restoreExternalMutationScrollAnchor(controller: OverlayScrollHost): boolean {
  const { host } = controller;
  const anchor = externalMutationScrollAnchors.get(host);
  if (!anchor || userScrollingHosts.has(host)) return false;
  const maxLeft = Math.max(0, host.scrollWidth - host.clientWidth);
  const maxTop = Math.max(0, host.scrollHeight - host.clientHeight);
  const left = anchor.rightPinned ? maxLeft : Math.min(anchor.left, maxLeft);
  const top = anchor.bottomPinned ? maxTop : Math.min(anchor.top, maxTop);
  if (host.scrollLeft === left && host.scrollTop === top) {
    externalMutationScrollAnchors.delete(host);
    return false;
  }
  if (host.scrollLeft !== left) host.scrollLeft = left;
  if (host.scrollTop !== top) host.scrollTop = top;
  controller.lastScrollLeft = host.scrollLeft;
  controller.lastScrollTop = host.scrollTop;
  return true;
}

/** Returns which declared overflow axes currently have scrollable content. */
function scrollableAxes(host: HTMLElement): { horizontal: boolean; vertical: boolean } {
  const style = getComputedStyle(host);
  return {
    horizontal: axisCanScroll(style.overflowX, host.scrollWidth, host.clientWidth),
    vertical: axisCanScroll(style.overflowY, host.scrollHeight, host.clientHeight),
  };
}

/** Returns whether an axis is native-scrollable and has overflow. */
function axisCanScroll(overflow: string, scrollSize: number, clientSize: number): boolean {
  return scrollableOverflowValues.has(overflow) && scrollSize - clientSize > 1;
}

/** Measures every host before applying any track styles to avoid repeated layout flushes. */
function layoutControllers(): void {
  const layouts = [...controllers.values()]
    .filter(controller => controller.host.isConnected)
    .map(measureController);
  for (const layout of layouts) applyHostLayout(layout);
}

/** Measures both overlay axes for one host without changing the DOM. */
function measureController(controller: OverlayScrollHost): HostLayout {
  const { host } = controller;
  const rect = host.getBoundingClientRect();
  const bounds = {
    left: Math.max(0, rect.left),
    top: Math.max(0, rect.top),
    right: Math.min(window.innerWidth, rect.right),
    bottom: Math.min(window.innerHeight, rect.bottom),
  };
  const horizontalVisible = controller.horizontalEnabled
    && host.scrollWidth - host.clientWidth > 1
    && bounds.right - bounds.left > scrollbarSize + scrollbarInset * 2;
  const verticalVisible = controller.verticalEnabled
    && host.scrollHeight - host.clientHeight > 1
    && bounds.bottom - bounds.top > scrollbarSize + scrollbarInset * 2;
  return {
    controller,
    horizontal: measureScrollbar(host, "horizontal", bounds, horizontalVisible, verticalVisible),
    vertical: measureScrollbar(host, "vertical", bounds, verticalVisible, horizontalVisible),
  };
}

/** Measures one fixed track and thumb without changing the DOM. */
function measureScrollbar(
  host: HTMLElement,
  direction: ScrollbarDirection,
  bounds: { left: number; top: number; right: number; bottom: number },
  visible: boolean,
  otherAxisVisible: boolean,
): ScrollbarLayout {
  if (!visible) {
    return {
      visible: false,
      left: 0,
      top: 0,
      width: 0,
      height: 0,
      trackLength: 0,
      thumbLength: 0,
      thumbOffset: 0,
      maxScroll: 0,
    };
  }
  const horizontal = direction === "horizontal";
  const visibleLength = horizontal ? bounds.right - bounds.left : bounds.bottom - bounds.top;
  const trailingInset = otherAxisVisible ? scrollbarSize + scrollbarInset : scrollbarInset;
  const trackLength = Math.max(0, visibleLength - scrollbarInset - trailingInset);
  const clientSize = horizontal ? host.clientWidth : host.clientHeight;
  const scrollSize = horizontal ? host.scrollWidth : host.scrollHeight;
  const scrollPosition = horizontal ? host.scrollLeft : host.scrollTop;
  const maxScroll = Math.max(0, scrollSize - clientSize);
  const thumbLength = Math.min(trackLength, Math.max(minimumThumbLength, trackLength * clientSize / scrollSize));
  const thumbTravel = Math.max(0, trackLength - thumbLength);
  const thumbOffset = maxScroll > 0
    ? thumbTravel * Math.max(0, Math.min(1, scrollPosition / maxScroll))
    : 0;
  const crossAxisInset = !horizontal && host.classList.contains("changes-tree") ? 0 : scrollbarInset;
  const verticalRight = !horizontal
    ? verticalScrollbarRight(host, bounds.right)
    : bounds.right;
  const horizontalOffset = horizontal
    ? horizontalScrollbarOffset(host)
    : 0;
  return {
    visible: true,
    left: horizontal ? bounds.left + scrollbarInset : verticalRight - scrollbarSize - crossAxisInset,
    top: horizontal
      ? bounds.bottom - scrollbarSize - scrollbarInset + horizontalOffset
      : bounds.top + scrollbarInset,
    width: horizontal ? trackLength : scrollbarSize,
    height: horizontal ? scrollbarSize : trackLength,
    trackLength,
    thumbLength,
    thumbOffset,
    maxScroll,
  };
}

/** Places diff scrollbars into existing hunk padding without increasing content height. */
function horizontalScrollbarOffset(host: HTMLElement): number {
  if (host.classList.contains("diff-side-by-side-pane")) return 10;
  if (host.classList.contains("diff-hunk")) return 4;
  return 0;
}

/** Places dialog-body scrollbars in the outer gutter while retaining content-height bounds. */
function verticalScrollbarRight(host: HTMLElement, fallback: number): number {
  if (!host.classList.contains("dashboard-confirm-dialog-content")) return fallback;
  const dialog = host.closest<HTMLElement>(".dashboard-confirm-dialog");
  return dialog
    ? Math.min(window.innerWidth, dialog.getBoundingClientRect().right)
    : fallback;
}

/** Applies previously measured geometry for both host axes. */
function applyHostLayout(layout: HostLayout): void {
  layout.controller.host.classList.toggle(
    "dashboard-overlay-scroll-horizontal",
    layout.horizontal.visible);
  layout.controller.host.classList.toggle(
    "dashboard-overlay-scroll-vertical",
    layout.vertical.visible);
  applyScrollbarLayout(layout.controller.horizontal, layout.horizontal);
  applyScrollbarLayout(layout.controller.vertical, layout.vertical);
}

/** Updates fixed track and thumb geometry for one axis. */
function applyScrollbarLayout(
  scrollbar: OverlayScrollbar,
  layout: ScrollbarLayout,
): void {
  if (!layout.visible) {
    concealScrollbar(scrollbar);
    scrollbar.track.hidden = true;
    return;
  }
  const horizontal = scrollbar.direction === "horizontal";
  scrollbar.trackLength = layout.trackLength;
  scrollbar.thumbLength = layout.thumbLength;
  scrollbar.maxScroll = layout.maxScroll;
  scrollbar.track.hidden = false;
  setTrackRect(scrollbar.track, layout.left, layout.top, layout.width, layout.height);
  if (horizontal) {
    scrollbar.thumb.style.width = `${scrollbar.thumbLength}px`;
    scrollbar.thumb.style.transform = `translate3d(${layout.thumbOffset}px, 0, 0)`;
  }
  else {
    scrollbar.thumb.style.height = `${scrollbar.thumbLength}px`;
    scrollbar.thumb.style.transform = `translate3d(0, ${layout.thumbOffset}px, 0)`;
  }
}

/** Applies one fixed overlay track rectangle. */
function setTrackRect(track: HTMLElement, left: number, top: number, width: number, height: number): void {
  track.style.left = `${left}px`;
  track.style.top = `${top}px`;
  track.style.width = `${width}px`;
  track.style.height = `${height}px`;
}

/** Reveals an axis and restarts its inactivity timer. */
function revealScrollbar(scrollbar: OverlayScrollbar): void {
  if (scrollbar.track.hidden) return;
  clearScrollbarHideTimer(scrollbar);
  scrollbar.track.classList.add("is-visible");
  if (!scrollbar.held && !scrollbar.drag) scheduleScrollbarHide(scrollbar);
}

/** Keeps a visible axis available while the pointer is over it. */
function holdScrollbar(scrollbar: OverlayScrollbar): void {
  scrollbar.held = true;
  clearScrollbarHideTimer(scrollbar);
}

/** Restarts auto-hide after the pointer leaves an axis. */
function releaseScrollbar(scrollbar: OverlayScrollbar): void {
  scrollbar.held = false;
  if (!scrollbar.drag) scheduleScrollbarHide(scrollbar);
}

/** Schedules one axis to disappear after scroll inactivity. */
function scheduleScrollbarHide(scrollbar: OverlayScrollbar): void {
  clearScrollbarHideTimer(scrollbar);
  scrollbar.hideTimer = window.setTimeout(() => {
    scrollbar.hideTimer = null;
    if (!scrollbar.held && !scrollbar.drag) scrollbar.track.classList.remove("is-visible");
  }, hideDelayMilliseconds);
}

/** Clears a pending auto-hide callback. */
function clearScrollbarHideTimer(scrollbar: OverlayScrollbar): void {
  if (scrollbar.hideTimer === null) return;
  window.clearTimeout(scrollbar.hideTimer);
  scrollbar.hideTimer = null;
}

/** Hides and resets an unavailable axis. */
function concealScrollbar(scrollbar: OverlayScrollbar): void {
  clearScrollbarHideTimer(scrollbar);
  scrollbar.drag = null;
  scrollbar.track.classList.remove("is-visible", "is-dragging");
}

/** Starts thumb dragging. */
function beginScrollbarPointer(
  host: HTMLElement,
  scrollbar: OverlayScrollbar,
  event: PointerEvent,
): void {
  if (event.pointerType === "mouse" && event.button !== 0) return;
  event.preventDefault();
  event.stopPropagation();
  revealScrollbar(scrollbar);
  const pointer = scrollbar.direction === "horizontal" ? event.clientX : event.clientY;
  scrollbar.drag = {
    pointerId: event.pointerId,
    pointerStart: pointer,
    scrollStart: scrollbar.direction === "horizontal" ? host.scrollLeft : host.scrollTop,
  };
  scrollbar.track.classList.add("is-dragging");
  scrollbar.thumb.setPointerCapture(event.pointerId);
}

/** Maps thumb pointer movement back to native host scrolling. */
function moveScrollbarPointer(
  host: HTMLElement,
  scrollbar: OverlayScrollbar,
  event: PointerEvent,
): void {
  if (scrollbar.drag?.pointerId !== event.pointerId) return;
  event.preventDefault();
  const pointer = scrollbar.direction === "horizontal" ? event.clientX : event.clientY;
  const thumbTravel = Math.max(0, scrollbar.trackLength - scrollbar.thumbLength);
  const scrollDelta = thumbTravel > 0
    ? (pointer - scrollbar.drag.pointerStart) * scrollbar.maxScroll / thumbTravel
    : 0;
  setHostScroll(host, scrollbar.direction, scrollbar.drag.scrollStart + scrollDelta);
}

/** Completes thumb dragging and restores auto-hide. */
function endScrollbarPointer(scrollbar: OverlayScrollbar, event: PointerEvent): void {
  if (scrollbar.drag?.pointerId !== event.pointerId) return;
  if (scrollbar.thumb.hasPointerCapture(event.pointerId)) scrollbar.thumb.releasePointerCapture(event.pointerId);
  scrollbar.drag = null;
  scrollbar.track.classList.remove("is-dragging");
  if (!scrollbar.held) scheduleScrollbarHide(scrollbar);
}

/** Updates the underlying native scroll position for one axis. */
function setHostScroll(host: HTMLElement, direction: ScrollbarDirection, value: number): void {
  if (direction === "horizontal") host.scrollLeft = value;
  else host.scrollTop = value;
}

/** Preserves wheel scrolling while a fixed overlay track is under the pointer. */
function forwardScrollbarWheel(host: HTMLElement, event: WheelEvent): void {
  const scale = event.deltaMode === WheelEvent.DOM_DELTA_LINE
    ? 16
    : event.deltaMode === WheelEvent.DOM_DELTA_PAGE
      ? Math.max(host.clientWidth, host.clientHeight)
      : 1;
  let left = event.deltaX * scale;
  let top = event.deltaY * scale;
  const canScrollHorizontal = host.scrollWidth - host.clientWidth > 1;
  const canScrollVertical = host.scrollHeight - host.clientHeight > 1;
  if (!canScrollVertical && canScrollHorizontal && Math.abs(left) < Math.abs(top)) {
    left = top;
    top = 0;
  }
  event.preventDefault();
  host.scrollBy({ left, top });
}
