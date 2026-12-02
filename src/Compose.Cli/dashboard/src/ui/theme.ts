////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/theme.ts
//
//  Abstract:
//      Internal dashboard theme contract and built-in Compose variants.
//

/** CSS custom properties controlling surface, text, and border colors. */
export const dashboardThemeColorTokens = [
  "--theme-surface-canvas",
  "--theme-surface-content",
  "--theme-surface-panel",
  "--theme-surface-control",
  "--theme-text-primary",
  "--theme-text-secondary",
  "--theme-text-tertiary",
  "--theme-border-default",
  "--theme-border-subtle",
  "--theme-overlay-base",
  "--theme-overlay-scrim",
] as const;

/** CSS custom properties controlling shadow and depth effects. */
export const dashboardThemeEffectTokens = [
  "--theme-shadow-surface",
  "--theme-shadow-dialog",
  "--theme-shadow-popover",
  "--theme-shadow-tooltip",
] as const;

/** All theme-overridable CSS custom properties, colors and effects combined. */
export const dashboardThemeTokens = [
  ...dashboardThemeColorTokens,
  ...dashboardThemeEffectTokens,
] as const;

/** Fixed semantic palette intentionally excluded from custom theme overrides. */
export const dashboardFixedPaletteTokens = [
  "--palette-blue",
  "--palette-green",
  "--palette-orange",
  "--palette-red",
  "--palette-purple",
] as const;

/** One overridable dashboard theme CSS custom property name. */
export type DashboardThemeToken = typeof dashboardThemeTokens[number];
/** Identifier for one of the dashboard's shipped light/dark themes. */
export type BuiltInDashboardThemeId = "compose-light" | "compose-dark";

/** Theme metadata plus optional token overrides reserved for future custom themes. */
export interface DashboardTheme {
  id: string;
  name: string;
  colorScheme: "light" | "dark";
  values?: Partial<Record<DashboardThemeToken, string>>;
}

/** Default light theme shipped with the dashboard. */
export const composeLightTheme: DashboardTheme = {
  id: "compose-light",
  name: "Compose Light",
  colorScheme: "light",
};

/** Default dark theme shipped with the dashboard. */
export const composeDarkTheme: DashboardTheme = {
  id: "compose-dark",
  name: "Compose Dark",
  colorScheme: "dark",
};

/** Lookup from built-in theme identifier to its theme definition. */
const builtInThemes: Record<BuiltInDashboardThemeId, DashboardTheme> = {
  "compose-light": composeLightTheme,
  "compose-dark": composeDarkTheme,
};

/** Returns the built-in theme matching the browser's preferred color scheme. */
export function preferredDashboardTheme(): DashboardTheme {
  return window.matchMedia("(prefers-color-scheme: dark)").matches
    ? composeDarkTheme
    : composeLightTheme;
}

export function resolveDashboardTheme(theme: "system" | BuiltInDashboardThemeId): DashboardTheme {
  return theme === "system" ? preferredDashboardTheme() : builtInThemes[theme];
}

/** Applies a theme's token overrides to the document root and records its identifier. */
export function applyDashboardTheme(theme: DashboardTheme): void {
  const root = document.documentElement;
  for (const token of dashboardThemeTokens) root.style.removeProperty(token);
  for (const [token, value] of Object.entries(theme.values ?? {})) {
    if (value) root.style.setProperty(token, value);
  }
  root.dataset.theme = theme.id;
}
