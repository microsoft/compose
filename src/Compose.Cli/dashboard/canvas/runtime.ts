// Copyright (C) Microsoft. All rights reserved.

import { execFile } from "node:child_process";
import { constants } from "node:fs";
import { access, stat } from "node:fs/promises";
import { delimiter, isAbsolute, resolve } from "node:path";
import { promisify } from "node:util";
import { RuntimeError } from "./errors";
import type { RuntimeSelection, RuntimeSnapshot } from "../shared/runtime_types";

export { RuntimeError } from "./errors";
export type { RuntimeSelection, RuntimeSnapshot } from "../shared/runtime_types";
export { canvasRestartReason } from "../shared/runtime_types";
const execute = promisify(execFile);
const packageVersionPattern = /^\d+\.\d+\.\d+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$/;

export interface RuntimeOptions {
  workspaceDirectory: string;
  canvasVersion: string;
  cliVersion: string;
  cliPath?: string | null;
  log(message: string): void;
}

/** Parses the full package version, not just the major/minor/patch displayed in Health. */
export function cliVersion(output: string): string {
  const match = output.trim().match(/^(?:Microsoft\.)?Compose\.dll\s*:\s*(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)(?:\+|\s|$)/m);
  const value = match?.[1] ?? output.trim().split("+")[0];
  if (!packageVersionPattern.test(value)) {
    throw new RuntimeError("compose_version_invalid", "Compose did not return a recognizable version");
  }
  return value;
}

function validateCliPath(path: string | null | undefined): void {
  if (path !== undefined && path !== null && (typeof path !== "string" || !isAbsolute(path))) {
    throw new RuntimeError("compose_cli_path_invalid", "cliPath must be an absolute path to the Compose executable");
  }
}

async function executableFile(path: string): Promise<boolean> {
  try {
    await access(path, process.platform === "win32" ? constants.F_OK : constants.X_OK);
    return (await stat(path)).isFile();
  }
  catch (error) {
    if (["ENOENT", "ENOTDIR", "EACCES"].includes((error as NodeJS.ErrnoException).code ?? "")) return false;
    throw error;
  }
}

/** Resolves an existing executable without installation, cache writes, or PATH changes. */
export class ComposeRuntime {
  private readonly lifetime = new AbortController();
  private readonly listeners = new Set<(status: RuntimeSnapshot) => void>();
  private snapshot: RuntimeSnapshot;
  private verifiedSelection: RuntimeSelection | null = null;
  private resolving: Promise<RuntimeSelection> | null = null;
  private closed = false;

  constructor(private readonly options: RuntimeOptions) {
    if (!isAbsolute(options.workspaceDirectory) || !packageVersionPattern.test(options.cliVersion)
      || options.cliVersion.split("-")[0] !== options.canvasVersion) {
      throw new RuntimeError("compose_assets_invalid", "The required Compose CLI version does not match the canvas");
    }
    validateCliPath(options.cliPath);
    this.snapshot = { phase: "idle", requiredVersion: options.cliVersion, selection: null, error: null };
  }

  status(): RuntimeSnapshot {
    return { ...this.snapshot, selection: this.snapshot.selection ? { ...this.snapshot.selection } : null,
      error: this.snapshot.error ? { ...this.snapshot.error } : null };
  }

  subscribe(listener: (status: RuntimeSnapshot) => void): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  setCliPath(path: string): void {
    if (typeof path !== "string" || !path) throw new RuntimeError("compose_cli_path_invalid", "Supply an absolute executable path");
    validateCliPath(path);
    if (this.closed) throw new RuntimeError("compose_runtime_closed", "The Compose runtime service is closed");
    if (this.resolving) throw new RuntimeError("compose_cli_busy", "Wait for executable verification to finish before changing cliPath");
    this.options.cliPath = path;
    this.verifiedSelection = null;
    this.update({ phase: "idle", selection: null, error: null });
  }

  resolve(signal?: AbortSignal): Promise<RuntimeSelection> {
    if (this.resolving) return this.resolving;
    const operationSignal = signal ? AbortSignal.any([signal, this.lifetime.signal]) : this.lifetime.signal;
    const operation = this.resolveExecutable(operationSignal);
    this.resolving = operation;
    const clear = () => { if (this.resolving === operation) this.resolving = null; };
    void operation.then(clear, clear);
    return operation;
  }

  async close(): Promise<void> {
    this.closed = true;
    this.lifetime.abort();
    this.listeners.clear();
  }

  private update(update: Partial<RuntimeSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...update };
    for (const listener of this.listeners) listener(this.status());
  }

  private async probe(path: string, source: RuntimeSelection["source"], signal: AbortSignal): Promise<RuntimeSelection> {
    const commandOptions = {
      cwd: this.options.workspaceDirectory, timeout: 15000, maxBuffer: 1024 * 1024, windowsHide: true, signal,
    };
    const run = async (args: string[]) => {
      try { return (await execute(path, args, commandOptions)).stdout; }
      catch (error) {
        signal.throwIfAborted();
        throw new RuntimeError("compose_cli_failed",
          `Cannot run Compose at "${path}": ${error instanceof Error ? error.message : String(error)}`);
      }
    };
    const version = cliVersion(await run(["--version"]));
    if (version !== this.options.cliVersion) {
      throw new RuntimeError("compose_version_mismatch",
        `Compose CLI at "${path}" is ${version}; the canvas requires ${this.options.cliVersion}. Supply a matching executable path.`,
        version.split("-")[0]);
    }
    if (!(await run(["dashboard", "start", "--help"])).includes("--no-replace")) {
      throw new RuntimeError("compose_cli_incompatible", `Compose at "${path}" does not support safe dashboard startup`);
    }
    return { cliPath: path, version, source };
  }

  private async resolveExecutable(signal: AbortSignal): Promise<RuntimeSelection> {
    try {
      if (this.closed) throw new RuntimeError("compose_runtime_closed", "The Compose runtime service is closed");
      signal.throwIfAborted();
      this.update({ phase: "checking", selection: null, error: null });
      let path = this.options.cliPath ?? this.verifiedSelection?.cliPath;
      const source = this.options.cliPath ? "explicit" : this.verifiedSelection?.source ?? "path";
      if (path && !await executableFile(path)) {
        throw new RuntimeError("compose_cli_path_invalid", `cliPath "${path}" must name an existing executable file`);
      }
      if (!path) {
        const name = process.platform === "win32" ? "compose.exe" : "compose";
        for (const directory of (process.env.PATH ?? "").split(delimiter)) {
          signal.throwIfAborted();
          if (!directory) continue;
          const candidate = resolve(this.options.workspaceDirectory, directory, name);
          if (await executableFile(candidate)) { path = candidate; break; }
        }
      }
      if (!path) {
        throw new RuntimeError("compose_cli_missing",
          `Compose CLI ${this.options.cliVersion} was not found on PATH. Supply its absolute executable path to the agent.`);
      }
      const selection = await this.probe(path, source, signal);
      signal.throwIfAborted();
      this.verifiedSelection = { ...selection };
      this.update({ phase: "ready", selection: { ...selection }, error: null });
      return selection;
    }
    catch (error) {
      const failure = error instanceof RuntimeError ? error
        : new RuntimeError("compose_runtime_failed", error instanceof Error ? error.message : String(error));
      this.update({ phase: failure.code === "compose_cli_missing" ? "missing" : "failed",
        selection: null, error: { code: failure.code, message: failure.message } });
      this.options.log(failure.message);
      throw failure;
    }
  }
}
