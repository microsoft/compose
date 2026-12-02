////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      infrastructure/api.ts
//
//  Abstract:
//      API helpers for the Compose dashboard.
//

import { state } from "../state";

/** Header carrying the expected dashboard mutation action. */
export const browserActionHeader = "X-Compose-Dashboard-Action";
export const dashboardBackendUnavailableEventName = "dashboard-backend-unavailable";
export const dashboardBackendAvailabilityEventName = "dashboard-backend-availability";

/** Rejects disconnected backend actions without retrying mutations. */
async function dashboardFetch(path: string, options: RequestInit): Promise<Response> {
  const canvasBackend = typeof document !== "undefined"
    && document.body?.dataset.dashboardCanvas === "true" && !path.startsWith("/api/canvas/");
  if (canvasBackend && state.backendUnavailableReason) {
    throw new DashboardApiError(503, "compose_backend_unavailable", state.backendUnavailableReason);
  }
  let response: Response;
  try {
    response = await fetch(path, options);
  }
  catch (error) {
    if (canvasBackend && error instanceof TypeError && !options.signal?.aborted) {
      document.dispatchEvent(new CustomEvent(dashboardBackendUnavailableEventName, {
        detail: `The Compose backend could not be reached: ${error.message}`,
      }));
    }
    throw error;
  }
  if (!response.ok) {
    const error = await responseError(response);
    if (canvasBackend && error instanceof DashboardApiError && error.code === "compose_backend_unavailable") {
      document.dispatchEvent(new CustomEvent(dashboardBackendUnavailableEventName, { detail: error.message }));
    }
    throw error;
  }
  return response;
}

/**
 * Builds an API path scoped to the currently selected workspace and transform.
 * This is the frontend boundary that prevents accidental unscoped read-model calls.
 */
export function scopedApiPath(resource: string): string {
  if (!state.selectedWorkspaceId || !state.selectedTransformId) {
    throw new Error("Select a workspace and transform before loading dashboard data.");
  }
  const workspace = encodeURIComponent(state.selectedWorkspaceId);
  const transform = encodeURIComponent(state.selectedTransformId);
  return `/api/workspaces/${workspace}/transforms/${transform}/${resource}`;
}

/** Fetches typed JSON from a dashboard API path with optional cancellation. */
export async function getJson<T>(path: string, signal?: AbortSignal): Promise<T> {
  const response = await dashboardFetch(path, { headers: { Accept: "application/json" }, signal });
  return response.json() as Promise<T>;
}

/** Error returned by a dashboard API request. */
export class DashboardApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    message: string)
  {
    super(message);
    this.name = "DashboardApiError";
  }
}

/** Deletes a dashboard resource through a same-origin action request. */
export async function deleteJson<T = unknown>(path: string, action: string, body?: unknown): Promise<T> {
  const hasBody = body !== undefined;
  const response = await dashboardFetch(path, {
    method: "DELETE",
    headers: {
      Accept: "application/json",
      ...(hasBody ? { "Content-Type": "application/json" } : {}),
      [browserActionHeader]: action,
    },
    body: hasBody ? JSON.stringify(body) : undefined,
  });
  return response.json() as Promise<T>;
}

/** Replaces a dashboard resource through a same-origin action request. */
export async function putJson<T>(path: string, action: string, body: unknown): Promise<T> {
  const response = await dashboardFetch(path, {
    method: "PUT",
    headers: {
      Accept: "application/json",
      "Content-Type": "application/json",
      [browserActionHeader]: action,
    },
    body: JSON.stringify(body),
  });
  return response.json() as Promise<T>;
}

/** Executes a dashboard action through a same-origin POST request. */
export async function postActionJson<T = unknown>(
  path: string,
  action: string,
  body: unknown = {},
  signal?: AbortSignal): Promise<T> {
  const response = await dashboardFetch(path, {
    method: "POST",
    headers: {
      Accept: "application/json",
      "Content-Type": "application/json",
      [browserActionHeader]: action,
    },
    body: JSON.stringify(body),
    signal,
  });
  return response.json() as Promise<T>;
}

/** Builds a readable error from a failed dashboard API response. */
async function responseError(response: Response): Promise<Error> {
  const prefix = `${response.status} ${response.statusText}`;
  try {
    const body = dashboardApiErrorBody(await response.clone().json());
    return new DashboardApiError(
      response.status,
      String(body?.error ?? ""),
      dashboardApiErrorMessage(response.status, response.statusText, body));
  } catch (error) {
    const responseSyntaxError = error instanceof SyntaxError
      || error instanceof TypeError
      || (error instanceof DOMException && error.name === "SyntaxError");
    if (!responseSyntaxError) throw error;
  }
  return new DashboardApiError(response.status, "", prefix);
}

/** Formats dashboard API error response text. */
export function dashboardApiErrorMessage(status: number, statusText: string, body?: unknown): string {
  const prefix = `${status} ${statusText}`;
  const parsed = dashboardApiErrorBody(body);
  const message = String(parsed.message ?? parsed.error ?? "").trim();
  return message ? `${prefix}: ${message}` : prefix;
}

/** Narrows an unknown API error payload to the fields rendered by the dashboard. */
function dashboardApiErrorBody(value: unknown): { error?: unknown; message?: unknown } {
  return value && typeof value === "object"
    ? value as { error?: unknown; message?: unknown }
    : {};
}
