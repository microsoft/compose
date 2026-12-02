////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      ui/format.ts
//
//  Abstract:
//      Formatting helpers for the Compose dashboard.
//

/**
 * Pure formatting helpers shared by dashboard renderers, filters, and routes.
 * Keep these free of DOM/state dependencies so page modules can reuse them safely.
 */

export function formatTime(value: unknown): string {
  if (!value) return "-";
  const date = new Date(value as string);
  return Number.isNaN(date.valueOf()) ? String(value) : date.toLocaleString();
}

/** Formats duration for dashboard display. */
export function formatDuration(startValue: unknown, endValue: unknown): string {
  if (!startValue || !endValue) return "-";
  const start = new Date(startValue as string).getTime();
  const end = new Date(endValue as string).getTime();
  if (!Number.isFinite(start) || !Number.isFinite(end) || end < start) return "-";
  return formatDurationMs(end - start);
}

/** Formats a non-negative millisecond duration using compact dashboard units. */
export function formatDurationMs(value: unknown): string {
  if (value == null || value === "") return "-";
  const milliseconds = Math.max(0, Number(value));
  if (!Number.isFinite(milliseconds)) return "-";
  if (milliseconds < 0.001) {
    return `${Math.round(milliseconds * 1_000_000)}ns`;
  }
  if (milliseconds < 1) {
    const microseconds = milliseconds * 1000;
    const precision = microseconds < 10 ? 2 : microseconds < 100 ? 1 : 0;
    return `${trimDurationPrecision(microseconds, precision)}µs`;
  }
  if (milliseconds < 1000) {
    const precision = milliseconds < 10 ? 2 : 1;
    return `${trimDurationPrecision(milliseconds, precision)}ms`;
  }
  if (milliseconds < 60_000) {
    const precision = milliseconds < 10_000 ? 2 : 1;
    const seconds = Number((milliseconds / 1000).toFixed(precision));
    if (seconds < 60) return `${seconds}s`;
  }
  const totalSeconds = Math.round(milliseconds / 1000);
  const totalMinutes = Math.floor(totalSeconds / 60);
  if (totalMinutes < 60) {
    return `${totalMinutes}m ${totalSeconds % 60}s`;
  }
  return `${Math.floor(totalMinutes / 60)}h ${totalMinutes % 60}m`;
}

/** Rounds one sub-second duration without retaining insignificant zeroes. */
function trimDurationPrecision(value: number, precision: number): string {
  return String(Number(value.toFixed(precision)));
}

/** Formats clock for dashboard display. */
export function formatClock(value: unknown): string {
  if (!value) return "-";
  const date = new Date(value as string);
  return Number.isNaN(date.valueOf()) ? String(value) : date.toLocaleTimeString([], {
    hour: "numeric",
    minute: "2-digit",
  });
}

/** Formats a compact calendar date for dashboard display. */
export function formatShortDate(value: unknown): string {
  if (!value) return "-";
  const date = new Date(value as string);
  return Number.isNaN(date.valueOf()) ? String(value) : date.toLocaleDateString([], {
    month: "short",
    day: "numeric",
    year: "numeric",
  });
}

/** Returns the first eight characters of an identifier. */
export function shortId(value: unknown): string {
  return value ? String(value).slice(0, 8) : "-";
}

/** Converts an identifier using the server's StringUtils.ToKebabCase casing and separator rules. */
export function toKebabCase(value: string): string {
  const text = value.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "");
  let result = "";
  let previousWasLower = false;
  for (let index = 0; index < text.length; index++) {
    const character = text[index];
    if (character === " " || character === "_") {
      if (result && !result.endsWith("-")) result += "-";
      previousWasLower = false;
    } else {
      const upper = /\p{Lu}/u.test(character);
      if (upper && previousWasLower && !result.endsWith("-")) result += "-";
      const lower = character.toLowerCase();
      // Invariant server casing maps one UTF-16 character without expanding it.
      result += lower.length === 1 ? lower : character;
      previousWasLower = !upper && /\p{Ll}/u.test(character);
    }
  }
  return result;
}

/** Returns a stable compact hash for deterministic client-side identities. */
export function stableStringHash(value: unknown): string {
  const text = String(value ?? "");
  let hash = 0;
  for (let index = 0; index < text.length; index++) {
    hash = ((hash << 5) - hash + text.charCodeAt(index)) | 0;
  }
  return String(Math.abs(hash));
}

/** Truncates text to a maximum length. */
export function truncate(value: unknown, length: number): string {
  const text = String(value ?? "");
  return text.length <= length ? text : `${text.slice(0, length)}...`;
}

/** Returns unique non-empty trimmed strings. */
export function uniqueValues(values: unknown[] = []): string[] {
  const strings = values.filter((value): value is string => typeof value === "string" && value.trim().length > 0);
  return [...new Set(strings.map(value => value.trim()))];
}

/** Formats an identifier as a title label. */
export function titleLabel(value: unknown): string {
  const textValue = String(value ?? "")
    .replace(/([a-z0-9])([A-Z])/g, "$1 $2")
    .trim()
    .toLowerCase();
  return textValue ? textValue[0].toUpperCase() + textValue.slice(1) : "-";
}

/** Normalizes text for case-insensitive comparison. */
export function norm(value: unknown): string {
  return String(value ?? "").trim().toLowerCase();
}

/** Normalizes one dashboard search query. */
export function searchQuery(value: unknown): string {
  return String(value ?? "").trim().toLowerCase();
}
