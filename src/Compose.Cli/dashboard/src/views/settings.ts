////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/settings.ts
//
//  Abstract:
//      Global dashboard preferences using the shared dialog shell.
//

import { dashboardPreferencesStatusEventName,hasPendingDashboardPreferences,loadDashboardUserPreferences,updateDashboardUserPreferences } from "../infrastructure/preferences";
import { state } from "../state";
import type { DashboardUserPreferences } from "../types";
import { createDashboardEditorDialog, dashboardOverlayMessage, dashboardSegmentedControl, dashboardSwitch, setDashboardOverlayMessage, showDashboardDialog } from "../ui/dashboard";
import { disposeDomTree, el, registerDomDisposer } from "../ui/dom";
import { icon } from "../ui/icons";
import { applyDashboardNavigationLayout } from "../ui/navigation_layout";
import { applyDashboardTheme, resolveDashboardTheme } from "../ui/theme";
import { dashboardOverlayField } from "./view_shared";

/** Opens global preferences without changing the current page or selection. */
export async function showDashboardSettingsDialog(): Promise<void> {
  await loadDashboardUserPreferences();
  const preferences = state.userPreferences;
  const { dialog, content } = createDashboardEditorDialog("Settings", "gear", false);
  dialog.classList.add("dashboard-settings-dialog");
  dialog.querySelector(".dashboard-confirm-dialog-actions")!.remove();
  content.append(createDashboardSettingsPreferences(preferences));
  await showDashboardDialog(dialog, {
    focus: dialog,
    readResult: () => undefined,
    dispose: () => disposeDomTree(dialog),
  });
}

/** Builds global navigation and theme preferences using shared controls. */
function createDashboardSettingsPreferences(preferences: DashboardUserPreferences): HTMLElement {
  state.userPreferences = preferences;
  applyDashboardTheme(resolveDashboardTheme(preferences.theme));
  applyDashboardNavigationLayout(preferences.horizontalNavigation);
  const panel = el("section", "iteration-config-modal-content dashboard-settings-preferences");
  panel.setAttribute("aria-label", "Dashboard preferences");
  const message = dashboardOverlayMessage("", "error");
  const showError = (error: unknown) => {
    if (!panel.isConnected) return;
    if (hasPendingDashboardPreferences()) updateStatus();
    else setDashboardOverlayMessage(message,
      error instanceof Error ? error.message : "Could not save dashboard preferences.", "error");
  };
  const synchronize = () => {
    applyDashboardTheme(resolveDashboardTheme(state.userPreferences.theme));
    applyDashboardNavigationLayout(state.userPreferences.horizontalNavigation);
    if (!panel.isConnected) return;
    navigation.setAttribute("aria-checked", String(state.userPreferences.horizontalNavigation));
    for (const radio of theme.querySelectorAll<HTMLInputElement>("input")) {
      radio.checked = state.userPreferences.theme === radio.value;
    }
  };
  const updateStatus = () => {
    synchronize();
    if (hasPendingDashboardPreferences()) {
      const text = state.backendUnavailableReason
        ? "Changes are temporary while the backend is unavailable"
        : state.preferenceError ? "Changes are temporary because they could not be saved" : "Saving changes";
      setDashboardOverlayMessage(message, text,
        state.backendUnavailableReason || state.preferenceError ? "warning" : "neutral", true);
    }
    else setDashboardOverlayMessage(message, state.preferenceError ?? "", "error");
  };
  const navigation = dashboardSwitch("Horizontal navigation", preferences.horizontalNavigation, checked => {
    setDashboardOverlayMessage(message, "");
    void updateDashboardUserPreferences({ horizontalNavigation: checked }, synchronize, showError);
  });
  navigation.firstElementChild!.remove();
  const theme = dashboardSegmentedControl("settings-theme", "Theme", [
    { value: "system", label: "System", tooltip: "System theme" },
    { value: "compose-light", label: "Light", tooltip: "Light theme" },
    { value: "compose-dark", label: "Dark", tooltip: "Dark theme" },
  ], preferences.theme, value => {
    if (value !== "system" && value !== "compose-light" && value !== "compose-dark") {
      throw new Error(`Unsupported theme \`${value}\`.`);
    }
    setDashboardOverlayMessage(message, "");
    void updateDashboardUserPreferences({ theme: value }, synchronize, showError);
  });
  theme.classList.add("dashboard-settings-theme");
  for (const option of theme.querySelectorAll<HTMLElement>(".dashboard-segmented-option")) {
    const radio = option.querySelector<HTMLInputElement>("input")!;
    const glyph = option.querySelector<HTMLElement>("span")!;
    radio.setAttribute("aria-label", glyph.textContent!);
    glyph.setAttribute("aria-hidden", "true");
    if (radio.value === "system") glyph.replaceChildren(icon("monitor"));
    else glyph.textContent = radio.value === "compose-light" ? "☀" : "☾";
  }
  const navigationField = dashboardOverlayField("", navigation);
  const navigationDescription = el("p", "subtle dashboard-settings-description",
    "Show the navigation bar horizontally instead of vertically");
  navigationDescription.id = "settings-navigation-description";
  navigation.setAttribute("aria-describedby", navigationDescription.id);
  navigationField.prepend(navigationDescription);
  const themeField = dashboardOverlayField("", theme);
  const themeDescription = el("p", "subtle dashboard-settings-description",
    "Match your system theme or choose light or dark");
  themeDescription.id = "settings-theme-description";
  theme.setAttribute("aria-describedby", themeDescription.id);
  themeField.prepend(themeDescription);
  panel.append(themeField, navigationField);
  panel.append(message);
  document.addEventListener(dashboardPreferencesStatusEventName, updateStatus);
  registerDomDisposer(panel, () => document.removeEventListener(dashboardPreferencesStatusEventName, updateStatus));
  updateStatus();
  return panel;
}
