// Copyright (C) Microsoft. All rights reserved.

export interface RuntimeSelection {
  cliPath: string;
  version: string;
  source: "explicit" | "path";
}

export interface RuntimeSnapshot {
  phase: "idle" | "checking" | "ready" | "missing" | "failed";
  requiredVersion: string;
  selection: RuntimeSelection | null;
  error: { code: string; message: string } | null;
}

export interface CanvasRuntimeSnapshot extends RuntimeSnapshot {
  restartReason: CanvasRestartReason | null;
  inFlight: boolean;
}

export type CanvasRestartReason = "required" | "active" | "unavailable";

export function canvasRestartReason(code: string | undefined): CanvasRestartReason | null {
  switch (code) {
    case "dashboard_restart_required":
    case "compose_connection_cancelled":
      return "required";
    case "dashboard_iterations_active":
      return "active";
    case "dashboard_shutdown_identity_mismatch":
    case "dashboard_shutdown_protection_unavailable":
    case "dashboard_shutdown_state_unavailable":
    case "dashboard_restart_failed":
      return "unavailable";
    default:
      return null;
  }
}

export function canvasRestartMessage(reason: CanvasRestartReason): string {
  switch (reason) {
    case "active": return "A transform is running; force restart will interrupt active work";
    case "unavailable": return "The backend could not confirm safe shutdown; retry when it is available";
    case "required": return "Restart the backend to use the selected Compose CLI";
  }
}
