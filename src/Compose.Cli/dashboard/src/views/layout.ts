////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/layout.ts
//
//  Abstract:
//      Shared responsive layout updates across dashboard views.
//

import { updateEvidenceLedgerColumnLayout } from "./evidence_projection";
import { isOverflowingInline,positionOpenSelectDropdowns } from "./view_shared";

/** Updates scroll hints after a dashboard state change. */
export function updateScrollHints() {
  positionOpenSelectDropdowns();
  updateEvidenceLedgerColumnLayout();
}
/** Updates contract layout after a dashboard state change. */
export function updateContractLayout() {
  updateScrollHints();
  updateSummaryPillVisibility();
  updateReviewSummaryPriorities();
  updateChecklistIconAlignment();
}
/** Provides shared responsive summary pill visibility. */
export function updateSummaryPillVisibility() {
  for (const host of document.querySelectorAll<HTMLElement>(".dashboard-summary-pills")) {
    const pills = [...host.querySelectorAll<HTMLElement>(".dashboard-summary-pill")];
    host.classList.remove("hide-labels");
    for (const pill of pills) pill.removeAttribute("data-dashboard-pill-hidden");
    if (!isOverflowingInline(host)) continue;
    host.classList.add("hide-labels");
    if (!isOverflowingInline(host)) continue;
    for (const pill of pills.slice().reverse()) {
      pill.dataset.dashboardPillHidden = "true";
      if (!isOverflowingInline(host)) break;
    }
  }
}
/** Gives review titles and feedback indicators space before lower-priority summary badges. */
export function updateReviewSummaryPriorities() {
  for (const summary of document.querySelectorAll<HTMLElement>(
    "#view-review .review-node-outer > .review-node-summary, #view-review .review-node-middle > .review-node-summary")) {
    const title = summary.querySelector<HTMLElement>(
      ":scope > .review-node-title");
    if (!title) continue;
    const badges = [...summary.querySelectorAll<HTMLElement>(
      "[data-review-summary-priority]")]
      .sort((left, right) =>
        Number(left.dataset.reviewSummaryPriority)
        - Number(right.dataset.reviewSummaryPriority));
    for (const badge of badges) {
      badge.removeAttribute("data-review-summary-badge-hidden");
    }
    for (const badge of badges) {
      if (title.scrollWidth <= title.clientWidth + 1) break;
      badge.dataset.reviewSummaryBadgeHidden = "true";
    }
  }
}
/** Updates checklist icon alignment after a dashboard state change. */
export function updateChecklistIconAlignment() {
  for (const row of document.querySelectorAll("#contract-requirements .checklist-item")) {
    const textNode = row.querySelector("span:last-child");
    if (!textNode) continue;
    const textStyle = getComputedStyle(textNode);
    const lineHeight = Number.parseFloat(textStyle.lineHeight);
    const textHeight = textNode.getBoundingClientRect().height;
    const singleLine = Number.isFinite(lineHeight) && textHeight <= lineHeight * 1.35;
    row.classList.toggle("single-line", singleLine);
  }
}
