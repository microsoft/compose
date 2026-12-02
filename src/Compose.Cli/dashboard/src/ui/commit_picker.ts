////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/commit_picker.ts
//
//  Abstract:
//      Editable Git references and a paginated local-history picker.
//

import { createDashboardEditorDialog, dashboardChoiceControl, dashboardOverlayMessage, setDashboardOverlayMessage, showDashboardDialog } from "./dashboard";
import { el } from "./dom";
import { icon } from "./icons";

/** A local-history page bound to the selected repository scope. */
export interface DashboardCommitListing {
  repositories: string[];
  commits: { commit: string; subject: string }[];
  offset: number;
  limit: number;
  hasMore: boolean;
}

/** Background total for the current repository and search. */
export interface DashboardCommitCount {
  repositories: string[];
  count: number;
}

type CommitPageLoader = (offset: number, limit: number, search: string, signal: AbortSignal) => Promise<DashboardCommitListing>;
type CommitCountLoader = (search: string, signal: AbortSignal) => Promise<DashboardCommitCount>;

/** Compact editable revision field with the shared dashboard picker shell. */
export function createDashboardCommitInput(
  label: string, accessibleLabel: string, value: string, onError: (error: unknown) => void) {
  const element = el("div", "dashboard-commit-field");
  const caption = el("label", "dashboard-choice-label", label);
  const input = el("input", "dashboard-value");
  input.id = `review-${accessibleLabel.toLowerCase().replaceAll(" ", "-")}`;
  caption.htmlFor = input.id;
  input.type = "text";
  input.value = value;
  input.placeholder = "HEAD";
  input.autocomplete = "off";
  input.spellcheck = false;
  input.setAttribute("aria-label", accessibleLabel);
  input.title = "Enter a commit hash, branch, tag, or Git reference.";
  const browse = el("button", "dashboard-button dashboard-icon-button");
  browse.type = "button";
  browse.setAttribute("aria-label", `Choose ${accessibleLabel.toLowerCase()}`);
  browse.setAttribute("aria-haspopup", "dialog");
  browse.append(icon("chevron-down"));
  element.append(caption, input, browse);
  let listing: DashboardCommitListing | null = null;
  let loadPage: CommitPageLoader | undefined;
  let loadCount: CommitCountLoader | undefined;
  let picker: AbortController | null = null;
  let disposed = false;
  function setListing(
    next: DashboardCommitListing | null, reason: string, loader?: CommitPageLoader, counter?: CommitCountLoader): void {
    picker?.abort();
    listing = next;
    loadPage = loader;
    loadCount = counter;
    browse.disabled = next?.repositories.length !== 1 || !loader || !counter;
    browse.title = browse.disabled ? reason : `Choose ${accessibleLabel.toLowerCase()} from Git history`;
  }
  browse.addEventListener("click", async () => {
    if (!listing || !loadPage || !loadCount || browse.disabled || picker) return;
    const request = new AbortController();
    picker = request;
    try {
      const selected = await showCommitPicker(listing, input.value.trim(), loadPage, loadCount, request.signal);
      if (disposed || request.signal.aborted || selected === null) return;
      input.value = selected;
      input.dispatchEvent(new Event("input", { bubbles: true }));
      input.dispatchEvent(new Event("change", { bubbles: true }));
    }
    catch (error) {
      if (!disposed && !request.signal.aborted) onError(error);
    }
    finally {
      picker = null;
      if (!disposed && !request.signal.aborted) input.focus({ preventScroll: true });
    }
  });
  setListing(null, "Choose targets to load Git history.");
  return {
    element, input, setListing,
    dispose: () => { disposed = true; picker?.abort(); },
  };
}

function showCommitPicker(
  listing: DashboardCommitListing, selected: string, loadPage: CommitPageLoader, loadCount: CommitCountLoader,
  signal: AbortSignal): Promise<string | null> {
  const { dialog, content, accept } = createDashboardEditorDialog("Select commit", "git-branch", false);
  dialog.classList.add("dashboard-commit-picker");
  const toolbar = el("div", "dashboard-overlay-toolbar dashboard-commit-toolbar");
  const searchHost = el("div", "dashboard-overlay-search");
  const search = el("input", "dashboard-overlay-search-input");
  search.type = "search";
  search.placeholder = "Search commits by hash or message";
  search.maxLength = 256;
  search.setAttribute("aria-label", search.placeholder);
  searchHost.append(search);
  let page = listing;
  let offset = listing.offset;
  let limit = listing.limit;
  let pending = false;
  let error: string | null = null;
  let generation = 0;
  let timer: number | undefined;
  let request: AbortController | null = null;
  let totalCount: number | null = listing.hasMore ? null : listing.offset + listing.commits.length;
  let countError: string | null = null;
  let countRequest: AbortController | null = null;
  let closed = false;
  const size = dashboardChoiceControl("Commits per page",
    [25, 50, 100].map(value => ({ value: String(value), label: `Show ${value}` })),
    String(limit), value => {
      limit = Number(value);
      offset = 0;
      void reload();
    }, { standardButton: true, hideLabel: true });
  size.element.classList.add("dashboard-page-size-select");
  const previous = el("button", "dashboard-button dashboard-nav-button");
  previous.type = "button";
  previous.setAttribute("aria-label", "Previous commits");
  previous.append(icon("chevron-left"));
  const next = el("button", "dashboard-button dashboard-nav-button");
  next.type = "button";
  next.setAttribute("aria-label", "Next commits");
  next.append(icon("chevron-right"));
  const pagination = el("div", "dashboard-commit-pagination");
  pagination.append(previous, next);
  const retry = el("button", "dashboard-button dashboard-icon-button");
  retry.type = "button";
  retry.title = "Retry loading commits";
  retry.setAttribute("aria-label", retry.title);
  retry.append(icon("refresh"));
  toolbar.append(searchHost, size.element, pagination, retry);
  const entries = el("div", "dashboard-overlay-panel dashboard-picker-entries");
  entries.setAttribute("role", "group");
  entries.setAttribute("aria-label", "Commits");
  const message = dashboardOverlayMessage();
  content.append(toolbar, entries, message);
  let chosen = selected === "HEAD" || listing.commits.some(choice => choice.commit === selected) ? selected : null;
  function validateRepository(repositories: string[]): void {
    if (repositories.length !== 1 || repositories[0] !== listing.repositories[0]) {
      throw new Error("The selected repository changed. Close the picker and select the workspace targets again.");
    }
  }
  function updateStatus(): void {
    const end = offset + page.commits.length;
    let messageText = pending ? "Loading commits..." : error
      ?? (page.commits.length ? `Showing ${offset + 1}-${end}${totalCount === null ? "" : ` of ${totalCount}`} commits`
        : "No matching commits.");
    if (!pending && error === null && countError !== null) {
      messageText += ` Total unavailable: ${countError}`;
    }
    setDashboardOverlayMessage(message, messageText,
      !pending && (error !== null || countError !== null) ? "error" : "neutral");
    retry.hidden = error === null && countError === null;
    retry.disabled = pending || (error === null && countRequest !== null);
    retry.title = error !== null ? "Retry loading commits" : "Retry counting commits";
    retry.setAttribute("aria-label", retry.title);
  }
  async function reloadCount(): Promise<void> {
    countRequest?.abort();
    const controller = new AbortController();
    countRequest = controller;
    countError = null;
    updateStatus();
    try {
      const result = await loadCount(search.value.trim(), controller.signal);
      if (closed || controller.signal.aborted) return;
      validateRepository(result.repositories);
      if (!Number.isSafeInteger(result.count) || result.count < 0) {
        throw new Error("Git returned an invalid commit count.");
      }
      totalCount = result.count;
    }
    catch (reason) {
      if (closed || controller.signal.aborted) return;
      countError = reason instanceof Error ? reason.message : "Could not count commits.";
    }
    finally {
      if (!closed && countRequest === controller) {
        countRequest = null;
        updateStatus();
      }
    }
  }
  function render(): void {
    const query = search.value.trim().toLowerCase();
    const showHead = offset === 0 && (!query || "head current checked-out commit".includes(query));
    const choices = [
      ...(showHead ? [{ commit: "HEAD", subject: "Current checked-out commit" }] : []),
      ...page.commits,
    ];
    entries.replaceChildren();
    for (const choice of choices) {
      const button = el("button", "dashboard-select-option");
      button.type = "button";
      button.disabled = pending || error !== null;
      button.title = `${choice.commit}: ${choice.subject}`;
      button.setAttribute("aria-pressed", String(choice.commit === chosen));
      button.append(icon(choice.commit === chosen ? "check" : "git-branch"),
        el("span", "", `${choice.commit.slice(0, 8)} \u00b7 ${choice.subject}`));
      button.addEventListener("click", () => {
        chosen = choice.commit;
        for (const entry of entries.querySelectorAll("button")) {
          entry.setAttribute("aria-pressed", String(entry === button));
          entry.firstElementChild?.replaceWith(icon(entry === button ? "check" : "git-branch"));
        }
        accept.disabled = false;
      });
      entries.append(button);
    }
    entries.hidden = entries.childElementCount === 0;
    entries.setAttribute("aria-busy", String(pending));
    updateStatus();
    accept.disabled = pending || error !== null || chosen === null;
    previous.disabled = pending || offset === 0;
    previous.title = `Load ${limit} previous commits`;
    next.disabled = pending || error !== null || !page.hasMore;
    next.title = pending ? "Loading commits..." : error !== null ? "Retry loading commits first."
      : page.hasMore ? `Load ${limit} next commits`
      : query ? "No more matching commits in local history." : "No more commits in local history.";
    size.setDisabled(pending);
  }
  async function reload(): Promise<void> {
    window.clearTimeout(timer);
    request?.abort();
    const current = ++generation;
    const controller = new AbortController();
    request = controller;
    pending = true;
    error = null;
    render();
    if (totalCount === null && countRequest === null && countError === null) void reloadCount();
    try {
      const result = await loadPage(offset, limit, search.value.trim(), controller.signal);
      if (closed || controller.signal.aborted || current !== generation) return;
      validateRepository(result.repositories);
      page = result;
      if (!page.hasMore && (page.commits.length > 0 || offset === 0)) {
        totalCount = offset + page.commits.length;
        countRequest?.abort();
        countRequest = null;
        countError = null;
      }
      entries.scrollTop = 0;
    }
    catch (reason) {
      if (closed || controller.signal.aborted || current !== generation) return;
      error = reason instanceof Error ? reason.message : "Could not load commits.";
    }
    finally {
      if (!closed && current === generation) {
        pending = false;
        render();
      }
    }
  }
  previous.addEventListener("click", () => {
    offset = Math.max(0, offset - limit);
    void reload();
  });
  next.addEventListener("click", () => { offset += limit; void reload(); });
  retry.addEventListener("click", () => {
    const retryCount = countError !== null;
    if (error !== null) void reload();
    if (retryCount) void reloadCount();
  });
  entries.addEventListener("keydown", event => {
    if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
    const buttons = [...entries.querySelectorAll("button")];
    const index = buttons.findIndex(button => button === document.activeElement);
    event.preventDefault();
    buttons[(index + (event.key === "ArrowDown" ? 1 : -1) + buttons.length) % buttons.length]?.focus();
  });
  search.addEventListener("input", () => {
    window.clearTimeout(timer);
    request?.abort();
    countRequest?.abort();
    countRequest = null;
    totalCount = null;
    countError = null;
    generation++;
    offset = 0;
    pending = true;
    error = null;
    render();
    timer = window.setTimeout(() => { void reload(); }, 250);
  });
  search.addEventListener("keydown", event => {
    if (event.key !== "ArrowDown") return;
    event.preventDefault();
    entries.querySelector<HTMLButtonElement>("button:not(:disabled)")?.focus();
  });
  accept.addEventListener("click", () => { if (!accept.disabled) dialog.close("select"); });
  render();
  return showDashboardDialog(dialog, {
    signal,
    focus: search,
    onOpen: () => { if (totalCount === null) void reloadCount(); },
    readResult: () => dialog.returnValue === "select" && !accept.disabled ? chosen : null,
    dispose: () => {
      closed = true;
      generation++;
      window.clearTimeout(timer);
      request?.abort();
      countRequest?.abort();
      countRequest = null;
      totalCount = null;
      size.element.dispatchEvent(new Event("dashboard-choice-dispose"));
    },
  });
}
