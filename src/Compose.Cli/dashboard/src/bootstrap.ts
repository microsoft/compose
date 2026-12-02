import { defaultDashboardPreferences, parseDashboardPreferences } from "./infrastructure/preference_values";
import { positionDashboardNavigation } from "./ui/navigation_position";

const root = document.documentElement;
root.dataset.dashboardVersion = "__COMPOSE_DASHBOARD_VERSION__";
let preferences = { ...defaultDashboardPreferences };
try {
  const raw = root.dataset.dashboardPreferencesBootstrap;
  if (raw && !raw.startsWith("{{")) {
    const bootstrap = JSON.parse(raw);
    if (bootstrap.error) throw new Error(String(bootstrap.error));
    if (bootstrap.preferences) preferences = parseDashboardPreferences(bootstrap.preferences);
    else if (bootstrap.rows) preferences = parseDashboardPreferences(bootstrap.rows, true);
  }
}
catch (error) {
  const detail = error instanceof Error ? error.message : "Dashboard preferences could not be read.";
  root.dataset.dashboardPreferenceError = detail;
  console.warn("Using default dashboard preferences.", error);
}
root.dataset.dashboardInitialPreferences = JSON.stringify(preferences);
delete root.dataset.dashboardPreferencesBootstrap;
root.dataset.theme = preferences.theme === "system"
  ? window.matchMedia("(prefers-color-scheme: dark)").matches ? "compose-dark" : "compose-light"
  : preferences.theme;
positionDashboardNavigation(preferences.horizontalNavigation);
root.removeAttribute("data-dashboard-bootstrap-pending");
