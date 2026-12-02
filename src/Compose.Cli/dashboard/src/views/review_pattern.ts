////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/review_pattern.ts
//
//  Abstract:
//      Shared expected/forbidden pattern editor for transform contracts.
//

import type { PatternDefinitionSlotRange, TransformChangeFact, TransformContractAuthoringForm, TransformContractExpectedPattern, TransformContractForbiddenPattern, TransformReviewPatternFormPreview, TransformReviewPatternPreview, TransformReviewPatternPreviewRequest } from "../types";
import { createDashboardEditorDialog, dashboardOverlayMessage, dashboardSegmentedControl, dashboardSwitch, setDashboardOverlayMessage, showDashboardDialog, validateDashboardRequiredFields } from "../ui/dashboard";
import { el } from "../ui/dom";
import { icon } from "../ui/icons";
import { refreshOverlayScrollbars } from "../ui/scrollbars";
import { appendDiffCode, diffChangeFactsForLine, pairedChangedDiffRows, parseUnifiedDiffPatch, shouldHighlightChangedLine, type UnifiedDiffRow } from "./diff";
import { patternSlotFacts } from "./evidence_projection";
import { createGlobEditor } from "./glob_editor";
import { dashboardAddChip, dashboardOverlayField } from "./view_shared";

/** Role-specific pattern held locally until the surrounding contract is saved. */
export type ReviewPatternDraft =
  | { role: "expected"; pattern: TransformContractExpectedPattern }
  | { role: "forbidden"; pattern: TransformContractForbiddenPattern };

/** Edits and validates one expected or forbidden pattern without saving the contract. */
export function showReviewPatternEditor(
  draft: ReviewPatternDraft,
  existing: boolean,
  validate: (draft: ReviewPatternDraft) => Promise<void>,
  loadPreview: (request: TransformReviewPatternPreviewRequest, signal: AbortSignal) => Promise<TransformReviewPatternPreview>,
  signal: AbortSignal): Promise<ReviewPatternDraft | "remove" | null> {
  if (signal.aborted) return Promise.resolve(null);
  const forbidden = draft.role === "forbidden";
  let closed = false;
  const dialogTitle = `${existing ? "Edit" : "Add"} ${draft.role} pattern`;
  const { dialog, content, close, remove, accept } = createDashboardEditorDialog(
    dialogTitle, forbidden ? "ban" : "arrows", existing, forbidden ? "warning" : "primary");
  dialog.classList.add("review-pattern-dialog");
  content.classList.add("review-pattern-content");
  close.setAttribute("aria-label", "Close pattern editor");
  const title = el("input", "iteration-guidance-textarea review-pattern-title");
  title.type = "text";
  title.required = true;
  title.value = draft.pattern.title;
  title.placeholder = forbidden
    ? "A short title, such as \u201cNo hardcoded credentials\u201d"
    : "A short title, such as \u201cReplace deprecated API calls\u201d";
  title.setAttribute("aria-label", "Pattern title");
  const description = el("textarea", "iteration-guidance-textarea review-pattern-description");
  description.rows = 1;
  description.required = true;
  description.value = draft.pattern.description;
  description.placeholder = forbidden ? "Why this code must not be introduced" : "What should change, and why";
  description.setAttribute("aria-label", "Pattern description");
  content.append(dashboardOverlayField("Title", title), dashboardOverlayField("Description", description));
  const error = dashboardOverlayMessage("", "error");
  error.id = "review-pattern-error";
  /** Surfaces validation or native-edit failures within the open dialog. */
  function showError(message: string): void {
    setDashboardOverlayMessage(error, message, "error");
    error.scrollIntoView({ block: "nearest" });
  }
  const find = createPatternForm("Original source code",
    "Code before the change...", showError, schedulePreview, draft.pattern.find);
  const result = createPatternForm(forbidden ? "Forbidden source code" : "Modified source code",
    forbidden ? "Code that must not appear after the change..." : "Expected code after the change...",
    showError, schedulePreview, draft.role === "forbidden" ? draft.pattern.forbid : draft.pattern.ensure);
  const requiredFields = [title, description, find.snippet, result.snippet];
  let validationAttempted = false;
  /** Checks visible required fields after the first confirmation attempt. */
  function validateRequiredFields(flash = false): boolean {
    if (!validationAttempted) return true;
    error.hidden = true;
    return validateDashboardRequiredFields(requiredFields, flash);
  }
  content.addEventListener("input", () => validateRequiredFields());
  const forms = el("div", "review-pattern-forms");
  const controls = el("section", "dashboard-overlay-field review-pattern-operation-field");
  const globs = [...(draft.pattern.globs ?? [])];
  const globEditor = createGlobEditor({
    id: "review-pattern-glob",
    label: "File globs",
    help: "Counts show glob patterns, not files. Globs apply to the entire pattern; leave empty to use the transform's include and exclude globs, if any.",
    open: globs.length > 0,
    groups: [{ patterns: globs, label: "Included", tone: "info" }],
  });
  const previewError = dashboardOverlayMessage("", "error");
  let previewTimer: ReturnType<typeof setTimeout> | null = null;
  let previewRequest: AbortController | null = null;
  let previewKey = "";
  let previewContentKey = "";
  let composing = false;
  let matchOriginal = !!draft.pattern.find;
  let operation = draft.role === "expected" && draft.pattern.find
    ? draft.pattern.ensure ? "replace" : "remove"
    : draft.role === "expected" && draft.pattern.ensure ? "add" : "replace";
  /** Keeps both visible line-number gutters aligned as snippets grow. */
  function updateGutterWidth(): void {
    const lines = Math.max(find.element.hidden ? 1 : find.lineCount(), result.element.hidden ? 1 : result.lineCount());
    forms.style.setProperty("--review-pattern-line-digits", String(String(lines).length));
  }
  /** Cancels pending and in-flight highlighting for the current snippets. */
  function stopPreview(): void {
    if (previewTimer !== null) clearTimeout(previewTimer);
    previewTimer = null;
    previewRequest?.abort();
    previewRequest = null;
    forms.removeAttribute("aria-busy");
  }
  /** Includes only forms participating in the selected pattern operation. */
  function previewInput(): TransformReviewPatternPreviewRequest {
    return {
      before: find.element.hidden ? "" : find.snippet.value,
      after: result.element.hidden ? "" : result.snippet.value,
      beforePlaceholders: find.element.hidden ? [] : find.placeholderNames(),
      afterPlaceholders: result.element.hidden ? [] : result.placeholderNames(),
      beforeSelection: find.element.hidden ? "" : find.selection(),
      afterSelection: result.element.hidden ? "" : result.selection(),
      globs: [...globs],
    };
  }
  /** Applies highlighting only when the response still matches the current draft. */
  async function updatePreview(input: TransformReviewPatternPreviewRequest, key: string): Promise<void> {
    const controller = new AbortController();
    previewRequest = controller;
    try {
      const preview = await loadPreview(input, controller.signal);
      if (closed || controller.signal.aborted || previewRequest !== controller || previewKey !== key) return;
      const rows: UnifiedDiffRow[] = parseUnifiedDiffPatch(preview.diff);
      const paired = pairedChangedDiffRows(rows);
      if (!find.element.hidden) find.showPreview(
        rows.filter(row => row.kind === "removed"), preview.changeFacts, paired, preview.before, "old");
      if (!result.element.hidden) result.showPreview(
        rows.filter(row => row.kind === "added"), preview.changeFacts, paired, preview.after, "new", forbidden);
    }
    catch (reason) {
      if (closed || controller.signal.aborted || previewRequest !== controller) return;
      find.clearPreview();
      result.clearPreview();
      setDashboardOverlayMessage(previewError,
        `Live highlighting unavailable: ${reason instanceof Error ? reason.message : "Could not compare the snippets."}`, "error");
    }
    finally {
      if (previewRequest === controller) {
        previewRequest = null;
        forms.removeAttribute("aria-busy");
      }
    }
  }
  /** Debounces highlighting and clears stale ranges during edits or IME composition. */
  function schedulePreview(): void {
    if (closed || signal.aborted) return;
    const input = previewInput();
    const key = JSON.stringify(input);
    const contentKey = JSON.stringify({ ...input, beforeSelection: "", afterSelection: "" });
    if (key === previewKey && !composing) return;
    previewKey = composing ? "" : key;
    stopPreview();
    if (composing || contentKey !== previewContentKey) {
      find.clearPreview();
      result.clearPreview();
    }
    previewContentKey = composing ? "" : contentKey;
    previewError.hidden = true;
    if (composing || (!input.before && !input.after)) return;
    forms.setAttribute("aria-busy", "true");
    previewTimer = setTimeout(() => {
      previewTimer = null;
      void updatePreview(input, key);
    }, 120);
  }
  forms.addEventListener("input", event => {
    updateGutterWidth();
    if (event.target instanceof HTMLTextAreaElement && event.target.classList.contains("review-pattern-snippet")) {
      schedulePreview();
    }
  });
  for (const form of [find, result]) {
    form.snippet.addEventListener("compositionstart", () => {
      composing = true;
      schedulePreview();
    });
    form.snippet.addEventListener("compositionend", () => {
      composing = false;
      schedulePreview();
    });
  }
  /** Selects required snippets for Add, Remove, Replace, or conditional Forbid. */
  function updateForms(): void {
    find.element.hidden = forbidden ? !matchOriginal : operation === "add";
    result.element.hidden = !forbidden && operation === "remove";
    find.snippet.required = !find.element.hidden;
    result.snippet.required = !result.element.hidden;
    validateRequiredFields();
    updateGutterWidth();
    schedulePreview();
  }
  if (!forbidden) {
    controls.append(dashboardSegmentedControl("review-pattern-operation", "Type of change", [
      { value: "add", label: "Add", tooltip: "Introduces new code without replacing existing code", tone: "success" },
      { value: "remove", label: "Remove", tooltip: "Removes existing code without a replacement", tone: "danger" },
      { value: "replace", label: "Replace", tooltip: "Replaces existing code with new code" },
    ], operation, value => {
      operation = value;
      updateForms();
    }));
  }
  else {
    controls.append(dashboardSwitch("Match original code", matchOriginal, checked => {
      matchOriginal = checked;
      updateForms();
    }, () => "Only flag this forbidden code when the original source code also matches the same change."));
  }
  forms.append(find.element, result.element);
  updateForms();
  const codeHelp = el("p", "dashboard-confirm-dialog-detail",
    "Select an identifier or literal, then use + to make a placeholder for its matching occurrences in that snippet. Hover a placeholder or place the caret inside it to remove it.");
  codeHelp.id = "review-pattern-code-help";
  content.append(controls);
  content.append(forms, previewError, codeHelp, globEditor.element, error);
  let pending = false;
  let accepted: ReviewPatternDraft | null = null;
  /** Prevents confirmation from discarding pending glob text. */
  function updateConfirmState(): void {
    accept.disabled = pending || globEditor.hasPendingInput();
    accept.title = globEditor.hasPendingInput()
      ? "Add or cancel the pending glob before confirming the pattern." : "";
  }
  globEditor.element.addEventListener("input", updateConfirmState);
  globEditor.element.addEventListener("change", () => {
    updateConfirmState();
    schedulePreview();
  });
  /** Locks draft controls while confirmation validates the current pattern. */
  function setPending(value: boolean): void {
    pending = value;
    updateConfirmState();
    remove.disabled = value;
    accept.textContent = value ? "Checking..." : "Confirm";
    for (const input of content.querySelectorAll<HTMLInputElement | HTMLTextAreaElement | HTMLButtonElement>("input, textarea, button")) {
      input.disabled = value;
    }
  }
  /** Returns a validated pattern only after refreshing any stale placeholder analysis. */
  async function confirm(): Promise<void> {
    if (pending || globEditor.hasPendingInput()) return;
    validationAttempted = true;
    if (!validateRequiredFields(true)) return;
    error.hidden = true;
    try {
      const text = description.value.replace(/[\r\n\t\u2028\u2029]+/g, " ").trim();
      setPending(true);
      if ([find, result].some(form => !form.element.hidden && form.needsPlaceholderPreview())) {
        stopPreview();
        const input = previewInput();
        previewKey = JSON.stringify(input);
        await updatePreview(input, previewKey);
        if (closed) return;
      }
      const common = { id: draft.pattern.id, title: title.value.trim(), description: text, globs: previewInput().globs };
      const candidate: ReviewPatternDraft = forbidden
        ? { role: "forbidden", pattern: { ...common, find: matchOriginal ? find.value() : undefined, forbid: result.value()! } }
        : { role: "expected", pattern: {
          ...common,
          find: operation === "add" ? undefined : find.value(),
          ensure: operation === "remove" ? undefined : result.value(),
        } };
      await validate(candidate);
      if (closed) return;
      accepted = candidate;
      dialog.close("accept");
    }
    catch (reason) {
      if (closed) return;
      showError(reason instanceof Error ? reason.message : "Could not validate the pattern.");
    }
    finally {
      if (!closed) setPending(false);
    }
  }
  accept.addEventListener("click", () => { void confirm(); });
  return showDashboardDialog(dialog, {
    signal,
    focus: title,
    readResult: () => dialog.returnValue === "accept" ? accepted
      : dialog.returnValue === "remove" && existing ? "remove" : null,
    dispose: () => {
      closed = true;
      stopPreview();
      find.dispose();
      result.dispose();
    },
  });
}

/** Builds a labeled snippet editor with placeholder and preview controls. */
function createPatternForm(
  sourceLabel: string,
  placeholder: string,
  showError: (message: string) => void,
  previewChanged: () => void,
  form?: TransformContractAuthoringForm | null) {
  const snippet = el("textarea", "iteration-guidance-textarea review-pattern-snippet");
  snippet.rows = 1;
  snippet.spellcheck = false;
  snippet.value = form?.snippet ?? "";
  snippet.placeholder = placeholder;
  snippet.wrap = "off";
  snippet.setAttribute("aria-label", sourceLabel);
  snippet.setAttribute("aria-describedby", "review-pattern-code-help");
  const codeEditor = createSnippetEditor(snippet, showError, previewChanged, form?.placeholders ?? []);
  codeEditor.element.dataset.dashboardFieldSurface = "";
  const element = dashboardOverlayField(sourceLabel, codeEditor.element);
  element.classList.add("review-pattern-form");
  element.append(codeEditor.action);
  return {
    ...codeEditor,
    element,
    snippet,
    value: (): TransformContractAuthoringForm | undefined => {
      const text = snippet.value.trim();
      if (!text) {
        if (!snippet.required) return undefined;
        snippet.focus();
        throw new Error(`Enter the ${sourceLabel.toLowerCase()}.`);
      }
      return { snippet: text, placeholders: codeEditor.activePlaceholderNames() };
    },
  };
}

/** Keeps snippet editing, placeholder selection, and highlighted previews synchronized. */
function createSnippetEditor(
  snippet: HTMLTextAreaElement,
  showError: (message: string) => void,
  previewChanged: () => void,
  placeholders: readonly string[]) {
  const editor = el("div", "review-pattern-code-editor");
  const gutter = el("div", "review-pattern-code-gutter");
  gutter.setAttribute("aria-hidden", "true");
  const numbers = el("pre", "review-pattern-code-lines");
  gutter.append(numbers);
  const surface = el("div", "review-pattern-code-surface");
  const preview = el("div", "review-pattern-code-preview");
  preview.setAttribute("aria-hidden", "true");
  preview.inert = true;
  const previewLines = el("div", "review-pattern-code-preview-lines");
  preview.append(previewLines);
  surface.append(preview, snippet);
  editor.append(gutter, surface);
  const action = dashboardAddChip("Make placeholder");
  action.classList.add("review-pattern-placeholder-action");
  action.removeAttribute("title");
  action.dataset.dashboardControlTooltip = "";
  action.dataset.tooltipPlacement = "above";
  action.hidden = true;
  const lifetime = new AbortController();
  const names = new Set(placeholders);
  let registrationVersion = 0;
  let analyzedVersion = -1;
  let analyzedText: string | null = null;
  let slots: readonly PatternDefinitionSlotRange[] = [];
  let selectionSlots: readonly PatternDefinitionSlotRange[] = [];
  let lineStarts: number[] = [];
  let dragging = false;
  let hovered: PatternDefinitionSlotRange | undefined;
  let leaveTimer: ReturnType<typeof setTimeout> | undefined;
  let currentAction: { slot: PatternDefinitionSlotRange; remove: boolean } | null = null;
  let geometryKey = "";
  let hitRects: { slot: PatternDefinitionSlotRange; rect: DOMRect }[] = [];
  let lineCount = 0;
  /** Detects registrations that still need analysis against the current snippet. */
  function needsPlaceholderPreview(): boolean {
    return !!snippet.value.trim() && names.size > 0
      && (analyzedText !== snippet.value || analyzedVersion !== registrationVersion);
  }
  /** Retains selected source text while focus moves to its placeholder action. */
  function selection(): string {
    return document.activeElement === snippet || document.activeElement === action
      ? snippet.value.slice(snippet.selectionStart, snippet.selectionEnd) : "";
  }
  /** Converts one-based source coordinates to textarea selection offsets. */
  function offsets(slot: PatternDefinitionSlotRange): [number, number] {
    return [lineStarts[slot.startLine - 1] + slot.startColumn - 1,
      lineStarts[slot.endLine - 1] + slot.endColumn - 1];
  }
  /** Measures a placeholder across the highlighted preview's text nodes. */
  function slotRect(slot: PatternDefinitionSlotRange): DOMRect {
    const range = document.createRange();
    for (const end of [false, true]) {
      const line = (end ? slot.endLine : slot.startLine) - 1;
      const code = previewLines.children[line]?.firstElementChild;
      if (!code) throw new Error("Could not locate the placeholder's source line.");
      let offset = (end ? slot.endColumn : slot.startColumn) - 1;
      const walker = document.createTreeWalker(code, NodeFilter.SHOW_TEXT);
      let node = walker.nextNode();
      while (node && offset > (node.textContent?.length ?? 0)) {
        offset -= node.textContent?.length ?? 0;
        node = walker.nextNode();
      }
      if (!node) throw new Error("Could not locate the placeholder's source text.");
      if (end) range.setEnd(node, offset);
      else range.setStart(node, offset);
    }
    return range.getBoundingClientRect();
  }
  /** Caches placeholder hit regions until editor geometry or scrolling changes. */
  function visibleSlots(): typeof hitRects {
    const bounds = snippet.getBoundingClientRect();
    const key = [bounds.x, bounds.y, bounds.width, bounds.height, snippet.scrollLeft, snippet.scrollTop].join(",");
    if (key !== geometryKey) {
      geometryKey = key;
      hitRects = slots.map(slot => ({ slot, rect: slotRect(slot) })).filter(({ rect }) =>
        rect.bottom > bounds.top && rect.top < bounds.bottom && rect.right > bounds.left && rect.left < bounds.right);
    }
    return hitRects;
  }
  /** Clears the contextual action when no current placeholder can be targeted. */
  function hideAction(): void {
    action.hidden = true;
    currentAction = null;
  }
  /** Positions Make/Remove at the current valid selection, caret, or hovered slot. */
  function updateAction(): void {
    if (analyzedText !== snippet.value || analyzedVersion !== registrationVersion
      || dragging || snippet.disabled || !snippet.getClientRects().length) {
      hideAction();
      return;
    }
    const focused = document.activeElement === snippet;
    const start = snippet.selectionStart;
    const end = snippet.selectionEnd;
    let target = document.activeElement === action ? currentAction : null;
    if (focused && start !== end) {
      const overlap = slots.find(slot => {
        const [left, right] = offsets(slot);
        return left < end && right > start;
      });
      const exact = (slot: PatternDefinitionSlotRange) => {
        const [left, right] = offsets(slot);
        return left === start && right === end;
      };
      const candidate = overlap ? exact(overlap) ? overlap : undefined : selectionSlots.find(exact);
      target = candidate ? { slot: candidate, remove: !!overlap } : null;
    }
    else if (!target) {
      const slot = hovered ?? (focused ? slots.find(item => {
        const [left, right] = offsets(item);
        return left <= start && start < right;
      }) : undefined);
      target = slot ? { slot, remove: true } : null;
    }
    if (!target) {
      hideAction();
      return;
    }
    const rect = slotRect(target.slot);
    const bounds = snippet.getBoundingClientRect();
    const parent = action.parentElement!.getBoundingClientRect();
    if (rect.bottom <= bounds.top || rect.top >= bounds.bottom || rect.right <= bounds.left || rect.left >= bounds.right) {
      hideAction();
      return;
    }
    const label = target.remove ? "Remove placeholder" : "Make placeholder";
    action.setAttribute("aria-label", label);
    action.setAttribute("aria-description", `Applies to matching occurrences of ${target.slot.name} in this snippet.`);
    action.dataset.tooltip = label;
    if (!currentAction || currentAction.remove !== target.remove) action.lastElementChild!.replaceWith(icon(target.remove ? "x" : "plus"));
    currentAction = target;
    action.hidden = false;
    action.style.left = `${Math.max(bounds.left, Math.min(rect.right + 4, bounds.right - action.offsetWidth)) - parent.left}px`;
    action.style.top = `${Math.max(bounds.top, Math.min(rect.top + (rect.height - action.offsetHeight) / 2, bounds.bottom - action.offsetHeight)) - parent.top}px`;
  }
  /** Keeps the placeholder action available while the pointer enters it. */
  function cancelLeave(): void {
    clearTimeout(leaveTimer);
    leaveTimer = undefined;
  }
  /** Allows a short pointer transition from source text to its action. */
  function scheduleLeave(): void {
    if (leaveTimer !== undefined) return;
    leaveTimer = setTimeout(() => {
      leaveTimer = undefined;
      hovered = undefined;
      updateAction();
    }, 150);
  }
  // Keep the textarea's focus and selection through a pointer-activated toolbar action.
  action.addEventListener("pointerdown", event => {
    if (event.button === 0) event.preventDefault();
  });
  action.addEventListener("click", () => {
    if (!currentAction || needsPlaceholderPreview()) return;
    const { slot, remove } = currentAction;
    const [start, end] = offsets(slot);
    if (remove) names.delete(slot.name);
    else names.add(slot.name);
    registrationVersion++;
    hovered = undefined;
    snippet.focus({ preventScroll: true });
    snippet.setSelectionRange(start, end);
    previewChanged();
  });
  action.addEventListener("pointerenter", cancelLeave);
  action.addEventListener("pointerleave", () => { hovered = undefined; updateAction(); });
  snippet.addEventListener("pointermove", event => {
    if (analyzedText !== snippet.value || dragging) return;
    const hit = visibleSlots().find(({ rect }) =>
      event.clientX >= rect.left && event.clientX <= rect.right && event.clientY >= rect.top && event.clientY <= rect.bottom)?.slot;
    if (!hit && hovered) {
      scheduleLeave();
      return;
    }
    cancelLeave();
    hovered = hit;
    updateAction();
  });
  snippet.addEventListener("pointerleave", scheduleLeave);
  snippet.addEventListener("pointerdown", () => { dragging = true; hovered = undefined; hideAction(); });
  const stopDragging = () => { dragging = false; updateAction(); };
  document.addEventListener("pointerup", stopDragging, { signal: lifetime.signal });
  document.addEventListener("pointercancel", stopDragging, { signal: lifetime.signal });
  document.addEventListener("selectionchange", () => {
    if (document.activeElement !== snippet) return;
    hovered = undefined;
    cancelLeave();
    updateAction();
    previewChanged();
  }, { signal: lifetime.signal });
  for (const control of [snippet, action]) {
    control.addEventListener("focus", () => { updateAction(); previewChanged(); });
    control.addEventListener("blur", () => queueMicrotask(() => { updateAction(); previewChanged(); }));
  }
  window.addEventListener("resize", updateAction, { signal: lifetime.signal });
  document.addEventListener("scroll", updateAction, { capture: true, signal: lifetime.signal });
  /** Aligns highlighted text, line numbers, and hit regions with the textarea. */
  function syncScroll(): void {
    numbers.style.transform = `translateY(${-snippet.scrollTop}px)`;
    previewLines.style.transform = `translate(${-snippet.scrollLeft}px, ${-snippet.scrollTop}px)`;
    geometryKey = "";
    updateAction();
  }
  /** Removes stale highlighting and placeholder geometry without changing source text. */
  function clearPreview(): void {
    analyzedText = null;
    slots = [];
    selectionSlots = [];
    hovered = undefined;
    hitRects = [];
    geometryKey = "";
    hideAction();
    surface.classList.remove("has-preview");
    previewLines.replaceChildren();
  }
  /** Renders authoritative change and placeholder ranges over the current snippet. */
  function showPreview(
    changed: readonly UnifiedDiffRow[],
    facts: readonly TransformChangeFact[],
    paired: ReadonlySet<UnifiedDiffRow>,
    form: TransformReviewPatternFormPreview,
    side: "old" | "new",
    forbidden = false): void {
    if (!snippet.value) {
      clearPreview();
      return;
    }
    const changes = new Map(changed.map(row => [Number(row.kind === "removed" ? row.oldLine : row.newLine), row]));
    const fragment = document.createDocumentFragment();
    const lines = snippet.value.split("\n");
    const decoratedFacts = [...facts, ...patternSlotFacts(form.slots, side)];
    lineStarts = [0];
    for (let index = 0; index < lines.length; index++) {
      const change = changes.get(index + 1);
      const row: UnifiedDiffRow = {
        ...change,
        kind: forbidden ? "forbidden" : change?.kind ?? "context",
        text: lines[index],
        oldLine: index + 1,
        newLine: index + 1,
      };
      const line = el("div", `diff-line ${row.kind}`);
      const code = el("code");
      // Unchanged lines still carry placeholder ranges for this editor's source side.
      const lineFacts = diffChangeFactsForLine(
        { ...row, kind: side === "old" ? "removed" : "added" }, decoratedFacts);
      appendDiffCode(code, lines[index], lineFacts,
        row.kind, false, shouldHighlightChangedLine(change ?? row, !!change && paired.has(change)), false);
      line.append(code);
      fragment.append(line);
      lineStarts.push(lineStarts[index] + lines[index].length + 1);
    }
    previewLines.replaceChildren(fragment);
    slots = form.slots;
    selectionSlots = form.selectionSlots;
    analyzedText = snippet.value;
    analyzedVersion = registrationVersion;
    surface.classList.add("has-preview");
    syncScroll();
  }
  /** Refreshes line numbers and overlay geometry after native source edits. */
  function updateLines(): void {
    const count = snippet.value.split("\n").length;
    if (count !== lineCount) {
      const labels: string[] = [];
      for (let line = 1; line <= count; line++) labels.push(String(line));
      numbers.textContent = labels.join("\n");
      lineCount = count;
    }
    syncScroll();
    refreshOverlayScrollbars();
  }
  /** Applies indentation or paste edits through the browser's native undo history. */
  function replace(start: number, end: number, text: string, nextStart: number, nextEnd: number): void {
    const previousStart = snippet.selectionStart;
    const previousEnd = snippet.selectionEnd;
    const direction = snippet.selectionDirection;
    snippet.setSelectionRange(start, end);
    // Native insertion keeps indentation edits in the browser's undo/redo history.
    if (!snippet.ownerDocument.execCommand("insertText", false, text)) {
      snippet.setSelectionRange(previousStart, previousEnd, direction);
      showError("Could not edit the snippet. Type or paste the change instead.");
      return;
    }
    snippet.setSelectionRange(nextStart, nextEnd, direction);
    updateLines();
  }
  snippet.addEventListener("input", updateLines);
  snippet.addEventListener("scroll", syncScroll, { passive: true });
  snippet.addEventListener("paste", event => {
    if (event.defaultPrevented || snippet.disabled || snippet.readOnly) return;
    const pasted = event.clipboardData?.getData("text/plain");
    if (!pasted) return;
    const start = snippet.selectionStart;
    const end = snippet.selectionEnd;
    if (!/[\r\n]/.test(pasted) && (start !== 0 || end !== snippet.value.length)) return;
    const text = dedentSnippetPaste(pasted);
    if (text === pasted) return;
    event.preventDefault();
    replace(start, end, text, start + text.length, start + text.length);
  });
  snippet.addEventListener("keydown", event => {
    if (event.isComposing || event.altKey || event.shiftKey || snippet.disabled || snippet.readOnly) return;
    const indentKey = (event.ctrlKey || event.metaKey) && (event.key === "[" || event.key === "]");
    const newline = event.key === "Enter" && !event.ctrlKey && !event.metaKey;
    if (!indentKey && !newline) return;
    const value = snippet.value;
    const start = snippet.selectionStart;
    const end = snippet.selectionEnd;
    const lineStart = start === 0 ? 0 : value.lastIndexOf("\n", start - 1) + 1;
    if (newline) {
      const indentation = value.slice(lineStart, start).match(/^[ \t]*/)?.[0] ?? "";
      if (!indentation) return;
      event.preventDefault();
      const insertion = `\n${indentation}`;
      replace(start, end, insertion, start + insertion.length, start + insertion.length);
      return;
    }
    event.preventDefault();
    const lastPosition = end > start && value[end - 1] === "\n" ? end - 1 : end;
    const nextNewline = value.indexOf("\n", lastPosition);
    const lineEnd = nextNewline === -1 ? value.length : nextNewline;
    const lines = value.slice(lineStart, lineEnd).split("\n");
    const replacement: string[] = [];
    let position = lineStart;
    let nextStart = start;
    let nextEnd = end;
    for (const line of lines) {
      const removed = event.key === "[" ? line.match(/^(\t| {1,4})/)?.[0].length ?? 0 : 0;
      const prefix = event.key === "[" ? "" : line.startsWith("\t") ? "\t" : "    ";
      replacement.push(prefix + line.slice(removed));
      if (start >= position) nextStart += prefix.length - Math.min(removed, start - position);
      if (end >= position) nextEnd += prefix.length - Math.min(removed, end - position);
      position += line.length + 1;
    }
    const text = replacement.join("\n");
    if (text === value.slice(lineStart, lineEnd)) return;
    if (start !== end && start === lineStart) nextStart = start;
    replace(lineStart, lineEnd, text, nextStart, nextEnd);
  });
  updateLines();
  return {
    element: editor, action, lineCount: () => lineCount, clearPreview, showPreview, selection,
    placeholderNames: () => [...names],
    needsPlaceholderPreview,
    activePlaceholderNames: (): string[] => {
      if (needsPlaceholderPreview()) {
        throw new Error("Could not verify placeholders. Wait for live highlighting, or shorten the snippet and try again.");
      }
      // Retain registrations locally so source undo restores them; only save current matches.
      return [...new Set(slots.map(slot => slot.name))];
    },
    dispose: () => { lifetime.abort(); cancelLeave(); },
  };
}

/** Removes common indentation from multiline paste while preserving relative spacing. */
function dedentSnippetPaste(text: string): string {
  const tabSize = 4;
  const lines = text.replace(/\r\n?/g, "\n").split("\n");
  const prefixes: string[] = [];
  let margin = Infinity;
  for (const line of lines) {
    const prefix = line.match(/^[ \t]*/)?.[0] ?? "";
    prefixes.push(prefix);
    if (prefix.length === line.length) continue;
    let column = 0;
    for (const character of prefix) column += character === "\t" ? tabSize - column % tabSize : 1;
    margin = Math.min(margin, column);
  }
  if (!Number.isFinite(margin) || margin === 0) return text;
  return lines.map((line, index) => {
    let column = 0;
    let remainingColumn = 0;
    let remaining = "";
    for (const character of prefixes[index]) {
      const next = column + (character === "\t" ? tabSize - column % tabSize : 1);
      const width = Math.max(0, next - Math.max(column, margin));
      if (width > 0) {
        // Keep tabs where their stops still align; preserve partial tabs as spaces.
        remaining += character === "\t" && width === tabSize - remainingColumn % tabSize
          ? "\t" : " ".repeat(width);
        remainingColumn += width;
      }
      column = next;
    }
    return remaining + line.slice(prefixes[index].length);
  }).join("\n");
}
