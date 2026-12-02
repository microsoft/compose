import { el } from "../ui/dom";
import { icon } from "../ui/icons";
import { dashboardOverlayMessage, setDashboardOverlayMessage } from "../ui/dashboard";
import { dashboardAddChip, dashboardOverlayPanel } from "./view_shared";

/** Edits file globs with shared chips, counts, and pending-input validation. */
export function createGlobEditor(options: {
  id: string;
  label: string;
  help: string;
  open?: boolean;
  groups: { patterns: string[]; label: string; tone: "info" | "warning" | "error" }[];
}) {
  const badges = el("span", "dashboard-overlay-panel-badges");
  const chips = el("div", "scope-chips");
  const results = el("div", "dashboard-overlay-results dashboard-glob-results");
  const body = el("div", "dashboard-overlay-panel-body");
  const legend = el("div", "dashboard-overlay-legend");
  const groups = options.groups.map(group => {
    const badge = el("span", `count-badge ${group.tone}`);
    const add = dashboardAddChip(`Add ${group.label.toLowerCase()} glob`, group.tone);
    badges.append(badge);
    if (options.groups.length > 1) {
      legend.append(el("span", `dashboard-overlay-legend-key ${group.tone}`, group.label));
    }
    return { ...group, badge, add };
  });
  legend.append(el("p", "dashboard-overlay-message dashboard-glob-help", options.help));
  const entry = el("div", "dashboard-glob-entry");
  const inputHost = el("div", "dashboard-overlay-search");
  const input = el("input", "dashboard-overlay-search-input");
  input.type = "text";
  input.autocomplete = "off";
  input.spellcheck = false;
  input.setAttribute("aria-describedby", `${options.id}-error`);
  inputHost.append(input);
  const add = el("button", "dashboard-button");
  add.type = "button";
  add.title = "Add glob";
  add.setAttribute("aria-label", add.title);
  add.append(icon("check"));
  const cancel = el("button", "dashboard-button");
  cancel.type = "button";
  cancel.title = "Cancel adding glob";
  cancel.setAttribute("aria-label", cancel.title);
  cancel.append(icon("x"));
  entry.append(inputHost, add, cancel);
  entry.hidden = true;
  const error = dashboardOverlayMessage("", "error");
  error.id = `${options.id}-error`;
  results.append(chips, entry, error);
  body.append(results, legend);
  const panel = dashboardOverlayPanel(options.label, body, badges, "dashboard-glob-editor", options.open ?? false);
  panel.id = options.id;
  let activeGroup: typeof groups[number] | null = null;
  const notify = () => body.dispatchEvent(new Event("change", { bubbles: true }));
  const resetError = () => {
    setDashboardOverlayMessage(error, "", "error");
    input.removeAttribute("aria-invalid");
  };
  const finishEntry = () => {
    input.value = "";
    entry.hidden = true;
    resetError();
    activeGroup?.add.focus();
    activeGroup = null;
    notify();
  };
  const render = () => {
    badges.hidden = groups.every(group => group.patterns.length === 0);
    chips.replaceChildren(...groups.map(group => group.add));
    for (const group of groups) {
      group.badge.textContent = `${group.patterns.length} ${group.label.toLowerCase()}`;
      group.badge.hidden = group.patterns.length === 0;
      group.patterns.forEach((pattern, index) => {
        const chip = el("button", `scope-chip scope-chip-editable ${group.tone}`);
        chip.type = "button";
        chip.title = `Remove ${group.label.toLowerCase()} glob`;
        chip.setAttribute("aria-label", `Remove ${group.label.toLowerCase()} glob ${pattern}`);
        const name = el("code", "scope-chip-label", pattern);
        chip.addEventListener("click", () => {
          group.patterns.splice(index, 1);
          render();
          group.add.focus();
          notify();
        });
        chip.append(name);
        chips.append(chip);
      });
    }
  };
  const addPattern = () => {
    if (!activeGroup) return;
    const pattern = input.value.trim();
    if (!pattern || activeGroup.patterns.includes(pattern)) {
      setDashboardOverlayMessage(error, !pattern ? "Enter a glob pattern."
        : `This ${activeGroup.label.toLowerCase()} glob is already listed.`, "error");
      input.setAttribute("aria-invalid", "true");
      input.focus();
      return;
    }
    activeGroup.patterns.push(pattern);
    render();
    finishEntry();
  };
  for (const group of groups) {
    group.add.addEventListener("click", () => {
      activeGroup = group;
      resetError();
      input.setAttribute("aria-label", `${group.label} glob`);
      input.placeholder = `${group.label} glob, e.g. src/**/*.cs`;
      add.title = `Add ${group.label.toLowerCase()} glob`;
      add.setAttribute("aria-label", add.title);
      entry.hidden = false;
      input.focus();
    });
  }
  input.addEventListener("input", resetError);
  input.addEventListener("keydown", event => {
    if (event.isComposing || (event.key !== "Enter" && event.key !== "Escape")) return;
    event.preventDefault();
    event.stopPropagation();
    if (event.key === "Enter") addPattern();
    else finishEntry();
  });
  add.addEventListener("click", addPattern);
  cancel.addEventListener("click", finishEntry);
  render();
  return { element: panel, hasPendingInput: () => input.value.trim().length > 0 };
}
