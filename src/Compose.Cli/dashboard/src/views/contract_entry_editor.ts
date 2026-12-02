////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      views/contract_entry_editor.ts
//
//  Abstract:
//      Shared requirement and validation editor. Callers own validation and persistence.
//

import type { TransformContractRequirement } from "../types";
import { createDashboardEditorDialog, dashboardOverlayMessage, setDashboardOverlayMessage, showDashboardDialog, validateDashboardRequiredFields } from "../ui/dashboard";
import { el } from "../ui/dom";
import { toKebabCase } from "../ui/format";
import { dashboardOverlayField } from "./view_shared";

/** Kinds of identified contract entries supported by the shared editor. */
export type ContractEntryKind = "requirement" | "validation";

/** Edits an identified contract entry without executing commands or saving the contract. */
export function showContractEntryEditor<T extends TransformContractRequirement & { command?: string }>(
  kind: ContractEntryKind,
  draft: T,
  existing: boolean,
  validate: (entry: T) => Promise<T>,
  signal: AbortSignal): Promise<T | "remove" | null> {
  if (signal.aborted) return Promise.resolve(null);
  const label = kind === "requirement" ? "Requirement" : "Validation";
  const { dialog, content, close, remove, accept } = createDashboardEditorDialog(
    `${existing ? "Edit" : "Add"} ${kind}`, kind === "requirement" ? "shield-check" : "check-circle", existing);
  dialog.classList.add("contract-entry-editor-dialog");
  close.setAttribute("aria-label", `Close ${kind} editor`);
  const id = el("input", "iteration-guidance-textarea contract-entry-editor-id");
  id.type = "text";
  id.required = true;
  id.spellcheck = false;
  id.autocomplete = "off";
  id.value = draft.id ?? "";
  id.placeholder = "A kebab-case identifier, such as \"build-check\"";
  id.setAttribute("aria-label", `${label} identifier`);
  const description = el("textarea", "iteration-guidance-textarea contract-entry-editor-description");
  description.rows = 1;
  description.required = true;
  description.value = draft.description;
  description.placeholder = kind === "requirement"
    ? "Describe a condition the transform must satisfy" : "What this validation does";
  description.setAttribute("aria-label", `${label} description`);
  const command = kind === "validation" ? el("input", "iteration-guidance-textarea contract-entry-editor-command") : null;
  if (command) {
    command.type = "text";
    command.required = true;
    command.spellcheck = false;
    command.autocomplete = "off";
    command.value = draft.command ?? "";
    command.placeholder = "Command to run, such as \"npm test\"";
    command.setAttribute("aria-label", "Validation command");
  }
  const error = dashboardOverlayMessage("", "error");
  content.append(
    dashboardOverlayField("Identifier", id),
    dashboardOverlayField("Description", description));
  if (command) content.append(dashboardOverlayField("Command", command));
  content.append(error);
  let attempted = false;
  let pending = false;
  let closed = false;
  let accepted: T | null = null;
  const fields = command ? [id, description, command] : [id, description];
  content.addEventListener("input", () => {
    if (attempted) validateDashboardRequiredFields(fields);
    error.hidden = true;
  });
  /** Normalizes after editing without interrupting typing or cursor movement. */
  function normalizeIdentifier(): void {
    id.value = toKebabCase(id.value);
    if (attempted) validateDashboardRequiredFields(fields);
  }
  id.addEventListener("blur", normalizeIdentifier);
  /** Returns a normalized entry only after required-field and caller validation. */
  async function confirm(): Promise<void> {
    if (pending) return;
    normalizeIdentifier();
    attempted = true;
    error.hidden = true;
    if (!validateDashboardRequiredFields(fields, true)) return;
    pending = true;
    for (const field of fields) field.disabled = true;
    accept.disabled = remove.disabled = true;
    accept.textContent = "Checking...";
    try {
      const candidate: T = {
        ...draft,
        id: id.value.trim(),
        description: description.value.replace(/[\r\n\t\u2028\u2029]+/g, " ").trim(),
        ...(command ? { command: command.value.trim() } : {}),
      };
      const normalized = await validate(candidate);
      if (closed) return;
      accepted = normalized;
      dialog.close("accept");
    }
    catch (reason) {
      if (closed) return;
      setDashboardOverlayMessage(error,
        reason instanceof Error ? reason.message : `Could not validate the ${kind} definition.`, "error");
      error.scrollIntoView({ block: "nearest" });
    }
    finally {
      pending = false;
      if (!closed) {
        for (const field of fields) field.disabled = false;
        accept.disabled = remove.disabled = false;
        accept.textContent = "Confirm";
      }
    }
  }
  accept.addEventListener("click", () => { void confirm(); });
  return showDashboardDialog(dialog, {
    signal,
    focus: id,
    readResult: () => dialog.returnValue === "accept" ? accepted
      : dialog.returnValue === "remove" && existing ? "remove" : null,
    dispose: () => { closed = true; },
  });
}
