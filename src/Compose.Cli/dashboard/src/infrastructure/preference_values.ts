import type { DashboardUserPreferences } from "../types";

/** Defaults also used when startup preferences cannot be read. */
export const defaultDashboardPreferences: Readonly<DashboardUserPreferences> = Object.freeze({
  theme: "system",
  horizontalNavigation: false,
  showReviewContext: false,
  compactReviewChanges: true,
  showMultipleCompactExamples: true,
  groupReviewOccurrencesByFile: true,
  inlineReviewFeedbackButtons: false,
  showPerTargetOutcomes: false,
  diffLayout: "inline",
  showDiffWhitespace: false,
  showDiffEditRegions: false,
  showDiffEvidence: true,
});

/** Stable storage keys shared by both frontend bootstrap paths. */
const preferenceKeys: Record<keyof DashboardUserPreferences, string> = {
  theme: "dashboard.theme",
  horizontalNavigation: "dashboard.horizontal_navigation",
  showReviewContext: "dashboard.review.show_surrounding_context",
  compactReviewChanges: "dashboard.review.compact_repeated_changes",
  showMultipleCompactExamples: "dashboard.review.show_multiple_examples",
  groupReviewOccurrencesByFile: "dashboard.review.group_occurrences_by_file",
  inlineReviewFeedbackButtons: "dashboard.review.inline_feedback_buttons",
  showPerTargetOutcomes: "dashboard.progress.show_per_target_outcomes",
  diffLayout: "dashboard.diff.layout",
  showDiffWhitespace: "dashboard.changes.show_whitespace",
  showDiffEditRegions: "dashboard.changes.show_edit_regions",
  showDiffEvidence: "dashboard.changes.show_evidence",
};

/** Validates known preferences without accepting unknown fields or malformed values. */
export function parseDashboardPreferences(value: unknown, stored = false): DashboardUserPreferences {
  if (!value || typeof value !== "object" || Array.isArray(value)) throw new Error("Dashboard preferences must be an object.");
  const source = value as Record<string, unknown>;
  const result = { ...defaultDashboardPreferences };
  for (const field of Object.keys(preferenceKeys) as Array<keyof DashboardUserPreferences>) {
    const key = stored ? preferenceKeys[field] : field;
    if (!Object.hasOwn(source, key)) continue;
    let preference = stored ? JSON.parse(String(source[key])) : source[key];
    if (typeof defaultDashboardPreferences[field] === "boolean") {
      if (typeof preference !== "boolean") throw new Error(`Dashboard user preference \`${key}\` is not a boolean JSON value.`);
    }
    else {
      if (typeof preference !== "string") throw new Error(`Dashboard user preference \`${key}\` is not a supported JSON value.`);
      preference = preference.trim().toLowerCase();
      const choices = field === "theme" ? ["system", "compose-light", "compose-dark"]
        : field === "diffLayout" ? ["inline", "side-by-side"] : ["name", "cost", "recent"];
      if (!choices.includes(preference)) throw new Error(`Unsupported dashboard user preference \`${key}\`: ${preference}.`);
    }
    Object.assign(result, { [field]: preference });
  }
  return result;
}

/** Reads the accepted startup snapshot without introducing persistent browser storage. */
export function initialDashboardPreferences(): DashboardUserPreferences {
  const saved = typeof document !== "undefined" ? document.documentElement.dataset.dashboardInitialPreferences : null;
  return saved ? parseDashboardPreferences(JSON.parse(saved)) : { ...defaultDashboardPreferences };
}
