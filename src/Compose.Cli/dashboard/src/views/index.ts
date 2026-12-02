////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/index.ts
//
//  Abstract:
//      Active page resource routing.
//

import type { EventFilterState } from "../state/event";
import type { PageResource } from "../infrastructure/page_resource";
import type { SequencedResourceValue } from "../infrastructure/sequenced_resource";
import type { DashboardView } from "../types";
import { bindChangesControls,createChangesPage,resetChangesPanel,setDiffFilter } from "./changes";
import { bindContractControls,createContractPage,resetContractPatternsPanel,setContractPatternFilter } from "./contract";
import { bindEventsControls,createProgressPage,resetEventTimelinePanel,setEventFilter } from "./progress";
import { bindProgressTargetControls,resetProgressTargetPanel,setTargetPageFilter } from "./progress_targets";
import { bindEvidenceControls,createEvidencePage,resetEvidencePanel,setEvidenceFilter } from "./evidence";
import { createHealthPage } from "./health";
import { bindReviewControls,createReviewPage,resetReviewPanel,setReviewFilter } from "./review";

/** Creates exactly one resource for the active hash view. */
export function createPageResource(
  view: DashboardView,
  eventFilters: EventFilterState): PageResource<SequencedResourceValue, SequencedResourceValue> {
  const resource = view === "transform"
    ? createContractPage()
    : view === "health"
      ? createHealthPage()
      : view === "review"
        ? createReviewPage()
        : view === "evidence"
          ? createEvidencePage()
          : view === "diff"
            ? createChangesPage()
            : createProgressPage(eventFilters);
  return resource as unknown as PageResource<SequencedResourceValue, SequencedResourceValue>;
}

/** Binds only controls owned by the active page. */
export function bindActivePageControls(view: DashboardView): void {
  if (view === "progress") {
    bindEventsControls();
    bindProgressTargetControls();
  }
  else if (view === "transform") bindContractControls();
  else if (view === "review") bindReviewControls();
  else if (view === "evidence") bindEvidenceControls();
  else if (view === "diff") bindChangesControls();
}

/** Routes one page filter action to its owning view module. */
export function setDashboardFilter(name: string, value: string): void {
  if (name.startsWith("target-")) setTargetPageFilter(name.slice("target-".length), value);
  else if (name.startsWith("contract-pattern-")) setContractPatternFilter(name.slice("contract-pattern-".length), value);
  else if (name.startsWith("review-")) setReviewFilter(name.slice("review-".length), value);
  else if (name.startsWith("diff-")) setDiffFilter(name.slice("diff-".length), value);
  else if (name.startsWith("evidence-")) setEvidenceFilter(name.slice("evidence-".length), value);
  else setEventFilter(name, value);
}

/** Resets page-owned filter and navigation state when its panel is collapsed. */
export function resetDashboardPanel(panel: HTMLElement): void {
  if (panel.matches(".target-panel")) resetProgressTargetPanel();
  else if (panel.matches(".event-stream-panel")) resetEventTimelinePanel();
  else if (panel.matches(".contract-patterns-panel")) resetContractPatternsPanel();
  else if (panel.matches(".evidence-ledger-panel")) resetEvidencePanel();
  else if (panel.matches(".review-panel, .review-observations-panel")) resetReviewPanel();
  else if (panel.matches("#diff-view")) resetChangesPanel();
}
