////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/preferences.ts
//
//  Abstract:
//      Root-database dashboard preference loading and serialized mutation ownership.
//

import { getJson,putJson } from "./api";
import { state } from "../state";
import type { DashboardUserPreferences } from "../types";
import { parseDashboardPreferences } from "./preference_values";

export const dashboardPreferencesStatusEventName = "dashboard-preferences-status";
let pendingPreferences: Partial<DashboardUserPreferences> = {};
const pendingRevisions = new Map<keyof DashboardUserPreferences, number>();
let pendingWrite: Promise<void> | null = null;
let preferenceReadRevision = 0;

function canvasPreferences(): boolean {
  return typeof document !== "undefined" && document.body?.dataset.dashboardCanvas === "true";
}

export function hasPendingDashboardPreferences(): boolean {
  return pendingRevisions.size > 0;
}

function notifyPreferenceStatus(): void {
  if (typeof document !== "undefined") document.dispatchEvent(new Event(dashboardPreferencesStatusEventName));
}

/** Writes only pending fields, preserving edits made while a save is in flight. */
export async function flushPendingDashboardPreferences(): Promise<void> {
  if (!canvasPreferences() || state.backendUnavailableReason || !hasPendingDashboardPreferences()) return;
  if (pendingWrite) return pendingWrite;
  const write = (async () => {
    while (!state.backendUnavailableReason && hasPendingDashboardPreferences()) {
      const patch = { ...pendingPreferences };
      const revisions = new Map(pendingRevisions);
      try {
        const saved = parseDashboardPreferences(await putJson<DashboardUserPreferences>(
          "/api/preferences", "save-dashboard-preferences", patch));
        for (const [key, revision] of revisions) {
          if (pendingRevisions.get(key) !== revision) continue;
          pendingRevisions.delete(key);
          delete pendingPreferences[key];
        }
        state.userPreferences = { ...saved, ...pendingPreferences };
        preferenceRevision++;
        state.preferenceError = null;
        notifyPreferenceStatus();
      }
      catch (error) {
        console.warn("Failed to save pending dashboard preferences.", error);
        state.preferenceError = error instanceof Error ? error.message : "Dashboard preferences could not be saved.";
        notifyPreferenceStatus();
        return;
      }
    }
  })();
  pendingWrite = write;
  try { await write; }
  finally { if (pendingWrite === write) pendingWrite = null; }
}

/** Serializes root-database preference writes in user interaction order. */
let preferenceWrite = Promise.resolve(state.userPreferences);
/** Latest optimistic preference mutation applied to the active dashboard. */
let preferenceRevision = 0;

/** Loads user-owned dashboard preferences from the root Compose database. */
export async function loadDashboardUserPreferences(): Promise<void> {
  if (canvasPreferences()) {
    if (state.backendUnavailableReason) return;
    const readRevision = ++preferenceReadRevision;
    const editRevision = preferenceRevision;
    try {
      const response = await getJson<DashboardUserPreferences>("/api/preferences");
      if (readRevision === preferenceReadRevision && editRevision === preferenceRevision) {
        const saved = parseDashboardPreferences(response);
        state.userPreferences = { ...saved, ...pendingPreferences };
        state.preferenceError = null;
        notifyPreferenceStatus();
      }
      await flushPendingDashboardPreferences();
    }
    catch (error) {
      if (readRevision !== preferenceReadRevision || editRevision !== preferenceRevision) return;
      console.warn("Failed to load dashboard preferences; retaining current values.", error);
      state.preferenceError = error instanceof Error ? error.message : "Dashboard preferences could not be loaded.";
      notifyPreferenceStatus();
    }
    return;
  }
  state.userPreferences = await getJson<DashboardUserPreferences>("/api/preferences");
}

/** Persists one partial dashboard preference update with optimistic rendering. */
export async function updateDashboardUserPreferences(
  update: Partial<DashboardUserPreferences>,
  onApplied: (
    preferences: DashboardUserPreferences,
    previous: DashboardUserPreferences) => void,
  onError?: (error: unknown) => void): Promise<void> {
  const previous = state.userPreferences;
  const optimistic = { ...previous, ...update };
  if (dashboardPreferencesEqual(previous, optimistic)) return;
  const revision = ++preferenceRevision;
  state.userPreferences = optimistic;
  if (canvasPreferences()) {
    pendingPreferences = { ...pendingPreferences, ...update };
    for (const key of Object.keys(update) as Array<keyof DashboardUserPreferences>) pendingRevisions.set(key, revision);
    onApplied(optimistic, previous);
    notifyPreferenceStatus();
    await flushPendingDashboardPreferences();
    if (state.preferenceError) onError?.(new Error(state.preferenceError));
    return;
  }
  onApplied(optimistic, previous);
  preferenceWrite = preferenceWrite
    .catch(() => state.userPreferences)
    .then(() => putJson<DashboardUserPreferences>(
      "/api/preferences",
      "save-dashboard-preferences",
      update));
  try {
    const preferences = await preferenceWrite;
    if (revision !== preferenceRevision) return;
    const prior = state.userPreferences;
    state.userPreferences = preferences;
    if (!dashboardPreferencesEqual(preferences, prior)) {
      onApplied(preferences, prior);
    }
  }
  catch (error) {
    console.warn("Failed to save dashboard preferences.", error);
    if (revision !== preferenceRevision) return;
    onError?.(error);
    try {
      const preferences = await getJson<DashboardUserPreferences>("/api/preferences");
      const prior = state.userPreferences;
      state.userPreferences = preferences;
      if (!dashboardPreferencesEqual(preferences, prior)) {
        onApplied(preferences, prior);
      }
    }
    catch (reloadError) {
      console.warn("Failed to reload dashboard preferences.", reloadError);
      onError?.(reloadError);
    }
  }
}

/** Compares complete dashboard preference snapshots. */
function dashboardPreferencesEqual(
  left: DashboardUserPreferences,
  right: DashboardUserPreferences): boolean {
  return left.theme === right.theme
    && left.horizontalNavigation === right.horizontalNavigation
    && left.showReviewContext === right.showReviewContext
    && left.compactReviewChanges === right.compactReviewChanges
    && left.showMultipleCompactExamples === right.showMultipleCompactExamples
    && left.groupReviewOccurrencesByFile === right.groupReviewOccurrencesByFile
    && left.inlineReviewFeedbackButtons === right.inlineReviewFeedbackButtons
    && left.showPerTargetOutcomes === right.showPerTargetOutcomes
    && left.diffLayout === right.diffLayout
    && left.showDiffWhitespace === right.showDiffWhitespace
    && left.showDiffEditRegions === right.showDiffEditRegions
    && left.showDiffEvidence === right.showDiffEvidence;
}
