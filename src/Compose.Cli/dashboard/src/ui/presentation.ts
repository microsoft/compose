////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/presentation.ts
//
//  Abstract:
//      Status and tone presentation helpers for the Compose dashboard.
//

import { norm } from "./format";
import type { TransformStatusPresentation } from "../types";

/**
 * Shared tone/status presentation rules.
 *
 * These helpers map backend lifecycle words to CSS tone classes and stable icon
 * choices. Keeping them centralized prevents individual views from drifting.
 */

export function statusPresentationTitle(presentation: TransformStatusPresentation | null | undefined): string {
  return stringValue(presentation?.label) ?? "Status unavailable";
}

/** Returns a backend status presentation tone. */
export function statusPresentationTone(presentation: TransformStatusPresentation | null | undefined): string {
  return stringValue(presentation?.tone) ?? "warning";
}

/** Returns a backend status presentation icon. */
export function statusPresentationIcon(presentation: TransformStatusPresentation | null | undefined): string {
  return stringValue(presentation?.icon) ?? "";
}

/** Maps a status value to a dashboard tone. */
export function statusTone(statusValue: unknown): string {
  const value = norm(statusValue);
  if (["blocked", "failed", "canceled", "error"].includes(value)) return "error";
  if (["warning", "missing", "unresolved", "degraded", "reconnecting", "needs review", "review"].includes(value)) return "warning";
  if (["completed", "success", "pass", "passed", "succeeded", "done", "ready", "captured", "connected", "required", "clear"].includes(value)) return "success";
  if (["queued", "running", "started", "info", "refreshing", "active"].includes(value)) return "info";
  return "neutral";
}

/** Returns a non-empty string value. */
function stringValue(value: unknown): string | null {
  const text = String(value ?? "").trim();
  return text || null;
}

/** Normalizes a tone to a supported dashboard class. */
export function toneClass(tone: unknown): string {
  const value = norm(tone);
  if (value === "success") return "success";
  if (value === "warning") return "warning";
  if (value === "error") return "error";
  if (value === "info") return "info";
  if (value === "insight") return "insight";
  return statusTone(value);
}
