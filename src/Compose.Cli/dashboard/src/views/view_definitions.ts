import type { DashboardView } from "../types";

/** Describes one control disabled by generic dashboard availability rendering. */
interface DashboardUnavailableControlDefinition {
  id: string;
  name: string;
  label: string;
  iconName?: string;
}

/** Availability panels and disabled controls declared for one dashboard view. */
interface DashboardViewDefinition {
  availabilityPanels?: string[];
  unavailableControls?: DashboardUnavailableControlDefinition[];
}

/** Passive page metadata consumed by generic dashboard availability rendering. */
export const dashboardViewDefinitions: Partial<Record<DashboardView, DashboardViewDefinition>> = {
  transform: {
    availabilityPanels: [".contract-summary-card"],
  },
  progress: {
    availabilityPanels: [".event-insights-panel", ".event-stream-panel"],
    unavailableControls: [
      { id: "target-tabs", name: "target-status", label: "All statuses" },
      { id: "target-window-size", name: "target-window", label: "Show 25" },
      { id: "event-kind-filter", name: "kind", label: "All kinds" },
      { id: "event-category-filter", name: "category", label: "All categories" },
      { id: "event-severity-filter", name: "severity", label: "Info+" },
      { id: "event-window-size", name: "window", label: "Show 250" },
      { id: "event-target-filter", name: "target", label: "All targets" },
    ],
  },
  review: {
    availabilityPanels: ["#review-summary-panel"],
    unavailableControls: [
      { id: "review-type-filter", name: "review-type", label: "All types" },
      { id: "review-target-filter", name: "review-target", label: "All targets" },
      {
        id: "review-options",
        name: "review-options",
        label: "Options",
        iconName: "sliders",
      },
    ],
  },
  evidence: {
    availabilityPanels: [".evidence-ledger-panel"],
    unavailableControls: [
      { id: "evidence-status-filter", name: "evidence-status", label: "All statuses" },
      { id: "evidence-type-filter", name: "evidence-type", label: "All evidence" },
      { id: "evidence-target-filter", name: "evidence-target", label: "All targets" },
      {
        id: "evidence-options",
        name: "evidence-options",
        label: "Options",
        iconName: "sliders",
      },
    ],
  },
  diff: {
    availabilityPanels: ["#diff-view"],
    unavailableControls: [
      { id: "diff-change-filter", name: "diff-change", label: "All changes" },
      { id: "diff-evidence-filter", name: "diff-evidence", label: "All evidence" },
      { id: "diff-target-filter", name: "diff-target", label: "All targets" },
      {
        id: "diff-options",
        name: "diff-options",
        label: "Options",
        iconName: "sliders",
      },
    ],
  },
};
