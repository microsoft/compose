---
name: compose-install
description: Resolve an existing Compose executable from PATH or a user-supplied path, and connect the dashboard.
---

# Resolve Compose CLI and Canvas Setup

Use before Compose commands when no verified executable is established or setup changed.
Reuse the workspace and transform ID. Basic CLI reads do not need a dashboard connection.
This skill does not install or update software, change PATH or package sources, create workspace
settings, authenticate models, or run transforms.

## Resolve the executable

1. Reuse an established verified absolute executable path when setup has not changed.
   An open workspace canvas can also supply it: read `status` without reopening the panel.
   Use `runtime.selection.cliPath` only when `runtime.phase` is `ready`.
   A verified CLI can support saved-state reads even if the backend connection is blocked.

2. Otherwise check PATH. On macOS/Linux, use `command -v compose`. On Windows, use
   `Get-Command compose -CommandType Application -ErrorAction SilentlyContinue`.
   Accept an application path, not a shell alias or function. Resolve it to an absolute path.
   Do not search caches, global-tool directories,
   or the filesystem for another installation.

3. If no executable is found, ask the user for its absolute path through `ask_user`.
   If a selected executable is invalid or fails verification, report its path and error,
   then ask for a corrected path. Do not silently fall back to another binary or offer an
   installer. A missing CLI is a setup blocker, not permission to install one.

4. Verify the selected executable with `--version` and the required command's `--help`.
   For dashboard use, verify `dashboard start --help` includes `--no-replace`.
   The canvas also requires its exact CLI version, including any prerelease suffix.
   A mismatch is a blocker; ask for a matching executable, not an update.
   Stop dependent commands if verification fails.

Retain the verified path in this conversation, not in a new state file. Every `compose ...`
example in the other skills means that executable, not an assumed PATH command. Quote it and
keep workspace anchoring and JSON output:

```bash
"<resolved-compose-path>" transform inspect <id-or-name> --workspace "<workspace-root>" --json
```

In PowerShell, use `& "<resolved-compose-path>" ...`. Give background tasks the exact executable
and absolute workspace. On failure, report the path, command, and error. Resolve again without
repeating a transform run, review refresh, or other mutation.

## Connect the dashboard

1. Prefer the declared `compose` canvas. Inspect its capabilities before use and select the
   intended provider if more than one declares it. Reuse the workspace's open instance.
   Opening Home needs no transform, installed CLI, or .NET SDK.
   Do not open a new panel just to resolve an executable or for explicit headless use.

2. For a new panel, pass the absolute `workspaceDirectory`, requested `route`, and verified
   `cliPath` when available. Without `cliPath`, the canvas checks PATH only.
   If an open panel needs a different executable, invoke its declared `set_cli_path` action
   with the absolute `cliPath`. Reopening an existing panel does not change its inputs.
   The action verifies the executable and reconnects without stopping a shared backend.
   Do not pass a package path; the canvas has no installer.

3. Read the returned state or `status`. `state: ready` means the backend connection is usable;
   an open panel alone does not. If the CLI is missing or invalid, use the resolution steps
   above, then `set_cli_path` on the same instance. Report other errors explicitly.
   Use declared `reconnect` for a connection retry; do not poll indefinitely.

4. Normal opening, executable selection, and reconnect never replace a shared backend.
   If a restart is required, direct the user to the existing Restart action.
   Force restart interrupts active transforms and needs its separate UI confirmation.
   Do not call private HTTP mutation endpoints or confirm restart dialogs for the user.

5. Without the Compose canvas, use the verified executable:

   ```bash
   compose dashboard status --json
   compose dashboard start --no-replace --json
   ```

   Open the returned URL in the browser canvas, or show it if no canvas is available.
   Use `--browser` only for an explicit system-browser request.
   A restart-required error is not permission to stop or replace a shared server.

Do not duplicate panels or servers, or repeat analysis or execution because dashboard attachment
failed. Use the dashboard for live observation, inspect for saved state, and explain for causes.
Use trace only for raw chronology, export, or headless terminal monitoring.
