////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/navigation_layout.ts
//
//  Abstract:
//      Repositions the shared dashboard navigation without recreating its controls.
//

import { configureDashboardActionTooltip, hideDashboardTooltip } from "./dashboard";
import { refreshOverlayScrollbars } from "./scrollbars";
import { positionDashboardNavigation } from "./navigation_position";

/** Tracks wordmark size changes for symmetric header spacing. */
let brandResizeObserver: ResizeObserver | null = null;

/** Browser-local acknowledgements when persistent storage is unavailable. */
const seenReviewIterations = new Map<string, number>();
/** Stops repeated storage failures after reporting the limitation. */
let reviewAttentionStorageAvailable = true;
/** Stable browser storage prefix for per-transform Review acknowledgements. */
export const reviewAttentionStoragePrefix = "compose.dashboard.review.seen:";

/** Loads the last viewed iteration without storing review content. */
function lastViewedReviewIteration(selectionKey: string): number {
  if (reviewAttentionStorageAvailable) {
    try {
      const saved = localStorage.getItem(`${reviewAttentionStoragePrefix}${selectionKey}`);
      if (saved !== null) {
        const iterationId = Number(saved);
        if (Number.isSafeInteger(iterationId) && iterationId >= 0) return iterationId;
        console.warn("Ignoring invalid Review attention history for the selected transform.");
      }
    }
    catch (error) {
      console.warn("Could not read Review attention history; acknowledgements will last only for this page session.", error);
      reviewAttentionStorageAvailable = false;
    }
  }
  return seenReviewIterations.get(selectionKey) ?? -1;
}

/** Acknowledges loaded Review results only in a visible document. */
export function acknowledgeDashboardReview(selectionKey: string, iterationId: number): void {
  if (document.hidden || lastViewedReviewIteration(selectionKey) >= iterationId) return;
  seenReviewIterations.set(selectionKey, iterationId);
  if (!reviewAttentionStorageAvailable) return;
  try {
    localStorage.setItem(`${reviewAttentionStoragePrefix}${selectionKey}`, String(iterationId));
  }
  catch (error) {
    console.warn("Could not save Review attention history; acknowledgements will last only for this page session.", error);
    reviewAttentionStorageAvailable = false;
  }
}

/** Shows unseen Review results separately from steady lifecycle status. */
export function applyDashboardNavigationAttention(
  view: "review" | "progress" | null,
  tone: "neutral" | "warning" | "info",
  selectionKey: string,
  iterationId: number): void {
  for (const button of document.querySelectorAll<HTMLElement>(
    '.nav-list [data-view-link="review"], .nav-list [data-view-link="progress"]')) {
    const enabled = !button.hidden && button.dataset.viewLink === view;
    const unseen = enabled && view === "review"
      && lastViewedReviewIteration(selectionKey) < iterationId;
    const dot = enabled && tone === "warning" ? "warning"
      : enabled && (view === "progress" || unseen) ? "info" : null;
    if (dot) button.dataset.navigationDot = dot;
    else delete button.dataset.navigationDot;
    button.toggleAttribute("data-navigation-unseen", unseen);
    if (enabled) {
      button.dataset.navigationAttention = tone;
      const description = view === "progress"
        ? "An iteration is currently running"
        : tone === "warning" ? "Changes need review" : "Changes are ready to review";
      button.setAttribute("aria-description", unseen ? `${description}. New results not yet viewed` : description);
    }
    else {
      delete button.dataset.navigationAttention;
      button.removeAttribute("aria-description");
    }
  }
}

/** Aligns header spacing with the visible wordmark inset. */
function alignDashboardHeaderEdges(): void {
  const header = document.querySelector<HTMLElement>(".dashboard-topbar")!;
  const wordmark = header.querySelector<HTMLElement>(".brand strong");
  if (!wordmark) return;
  const edgeGap = wordmark.getBoundingClientRect().left - header.getBoundingClientRect().left;
  header.style.setProperty("--dashboard-navigation-edge-gap",
    `${edgeGap + parseFloat(getComputedStyle(wordmark).paddingLeft)}px`);
}

/** Applies the saved navigation position while retaining controls and event ownership. */
export function applyDashboardNavigationLayout(horizontal: boolean): void {
  const brand = document.querySelector<HTMLElement>(".brand")!;
  const navigation = document.querySelector<HTMLElement>(".nav-list")!;
  const utilities = document.querySelector<HTMLElement>(".dashboard-sidebar-status")!;
  if (!positionDashboardNavigation(horizontal) && brandResizeObserver) return;
  hideDashboardTooltip();
  if (!brandResizeObserver) {
    brandResizeObserver = new ResizeObserver(alignDashboardHeaderEdges);
    brandResizeObserver.observe(brand);
    brandResizeObserver.observe(brand.querySelector("strong")!);
  }
  alignDashboardHeaderEdges();
  const health = utilities.querySelector<HTMLElement>(".dashboard-sidebar-health-button");
  if (health) health.dataset.tooltipPlacement = horizontal ? "below" : "above";
  for (const button of navigation.querySelectorAll<HTMLElement>("[data-view-link]")) {
    const label = button.textContent?.trim() ?? "";
    button.setAttribute("aria-label", label);
    if (horizontal) configureDashboardActionTooltip(button, label, "below");
    else {
      delete button.dataset.tooltip;
      delete button.dataset.dashboardButtonTooltip;
      delete button.dataset.tooltipPlacement;
    }
  }
  refreshOverlayScrollbars();
  window.dispatchEvent(new Event("resize"));
}
