// Copyright (C) Microsoft. All rights reserved.
// Locates Compose and starts or reuses a version-compatible dashboard backend.

import { execFile } from "node:child_process";
import { readFile, stat } from "node:fs/promises";
import { isAbsolute, resolve } from "node:path";
import { promisify } from "node:util";
import { cliVersion } from "./runtime.mjs";
import { dashboardDataRoot } from "./preferences.mjs";

const execute = promisify(execFile);

/** Gives callers a stable failure code without depending on the Copilot SDK. */
export function dashboardError(code, message) {
    return Object.assign(new Error(message), { code });
}

/** Reads the generated frontend release identity from this distribution. */
export async function dashboardRelease() {
    const release = JSON.parse(await readFile(new URL("./copilot-extension.json", import.meta.url), "utf8"));
    if (!/^\d+\.\d+\.\d+$/.test(release.releaseVersion) || !/^[a-f0-9]{64}$/.test(release.assetHash)) {
        throw dashboardError("compose_assets_invalid", "The Compose frontend release metadata is invalid. Reinstall this extension.");
    }
    const version = release.cliVersion ?? release.releaseVersion;
    if (!/^\d+\.\d+\.\d+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$/.test(version)
        || version.split("-")[0] !== release.releaseVersion) {
        throw dashboardError("compose_assets_invalid", "The required Compose package version is invalid.");
    }
    return { version: release.releaseVersion, cliVersion: version, assetVersion: release.assetHash };
}

/** Anchors backend commands to an existing workspace, not the extension folder. */
export async function resolveDashboardOptions(input) {
    const workspaceDirectory = input.workspaceDirectory ?? process.cwd();
    if (!isAbsolute(workspaceDirectory) || !(await stat(workspaceDirectory)).isDirectory()) {
        throw dashboardError("compose_workspace_invalid", "workspaceDirectory must name an existing absolute directory.");
    }
    if (input.cliPath !== undefined && (typeof input.cliPath !== "string" || !isAbsolute(input.cliPath))) {
        throw dashboardError("compose_cli_path_invalid", "cliPath must be an absolute path to the Compose executable.");
    }
    return {
        workspaceDirectory: resolve(workspaceDirectory),
        cliPath: input.cliPath === undefined ? null : resolve(input.cliPath),
        route: input.route ?? "home",
        dataRoot: await dashboardDataRoot(resolve(workspaceDirectory)),
    };
}

/** Executes a bounded CLI query with argument arrays and no shell interpretation. */
async function runCli(options, args, signal) {
    try {
        const result = await execute(options.cliPath, args, {
            cwd: options.workspaceDirectory,
            timeout: 60000,
            maxBuffer: 8 * 1024 * 1024,
            windowsHide: true,
            encoding: "utf8",
            signal,
        });
        return result.stdout.trim();
    }
    catch (error) {
        signal?.throwIfAborted();
        let failure;
        try { failure = JSON.parse(String(error.stderr || error.stdout || "")).error; }
        catch (parseError) { if (!(parseError instanceof SyntaxError)) throw parseError; }
        if (typeof failure?.code === "string" && typeof failure?.message === "string") {
            throw dashboardError(failure.code, failure.message);
        }
        throw dashboardError("compose_cli_failed",
            `Compose could not run ${args.join(" ")}. ${String(error.stderr || error.stdout || error.message).trim()}`);
    }
}

/** Rejects non-loopback destinations and URLs containing credentials or routes. */
export function dashboardBackendUrl(value) {
    const url = new URL(value);
    if (url.protocol !== "http:" || !["127.0.0.1", "[::1]", "localhost"].includes(url.hostname)
        || url.username || url.password || url.pathname !== "/" || url.search || url.hash || !url.port) {
        throw dashboardError("compose_backend_url_invalid", "Compose must return an HTTP loopback dashboard URL with an explicit port.");
    }
    return url;
}

/** Fetches backend metadata without following redirects or waiting indefinitely. */
export async function readBackend(backendUrl, path, signal) {
    let response;
    try {
        response = await fetch(new URL(path, backendUrl), {
            redirect: "error",
            signal: signal ? AbortSignal.any([signal, AbortSignal.timeout(10000)]) : AbortSignal.timeout(10000),
            headers: { Accept: "application/json" },
        });
    }
    catch (error) {
        signal?.throwIfAborted();
        throw dashboardError("compose_backend_unavailable", `The Compose backend could not be reached: ${error.message}`);
    }
    if (!response.ok) throw dashboardError("compose_backend_unavailable", `Compose returned HTTP ${response.status} for ${path}.`);
    return response;
}

/** Confirms the server identity and frontend compatibility before serving actions. */
export async function verifyDashboardBackend(backend, release, signal) {
    const health = await (await readBackend(backend.url, "/api/health", signal)).json();
    if (health.serverId !== backend.serverId) {
        throw dashboardError("compose_backend_changed", "The dashboard server identity changed. Reconnect the Compose canvas.");
    }
    const version = cliVersion(health.version);
    const required = release.cliVersion ?? release.version;
    if (version !== required) {
        throw dashboardError("compose_version_mismatch",
            `Compose backend version ${version} does not match required version ${required}`);
    }
    return version;
}

/** Replacement is allowed only after an explicit restart action. */
export async function connectDashboardBackend(options, runtime, signal, allowServerReplacement = false, force = false) {
    const release = await dashboardRelease();
    const selection = await runtime.resolve(signal);
    options = { ...options, cliPath: selection.cliPath };
    if (force) {
        if (!allowServerReplacement) throw dashboardError("compose_force_confirmation_required", "Force restart requires an explicit restart action");
        const status = JSON.parse(await runCli(options, ["dashboard", "status", "--json"], signal));
        const server = status.server;
        if (status.running !== true || typeof server?.host !== "string" || typeof server?.port !== "number"
            || typeof server?.serverId !== "string" || !server.serverId.trim()) {
            throw dashboardError("dashboard_shutdown_state_unavailable", "The running backend could not be verified before force restart");
        }
        const host = server.host.includes(":") && !server.host.startsWith("[") ? `[${server.host}]` : server.host;
        const url = dashboardBackendUrl(`http://${host}:${server.port}/`);
        let health;
        try { health = await (await readBackend(url, "/api/health", signal)).json(); }
        catch (error) {
            signal?.throwIfAborted();
            if (error.code !== "compose_backend_unavailable" && !(error instanceof SyntaxError)) throw error;
            throw dashboardError("dashboard_shutdown_state_unavailable", "The running backend could not be verified before force restart");
        }
        if (health.serverId !== server.serverId || health.supportsProtectedShutdown !== true) {
            throw dashboardError("dashboard_shutdown_state_unavailable", "The running backend could not be verified before force restart");
        }
    }
    // The CLI also checks the binary stamp when reusing a server; version equality alone is not enough for local builds.
    const args = ["dashboard", "start", "--port", "0"];
    if (!allowServerReplacement) args.push("--no-replace");
    if (force) args.push("--force");
    args.push("--json");
    const result = JSON.parse(await runCli(options, args, signal));
    const backend = { url: dashboardBackendUrl(result.url), serverId: result.serverId, runtime: selection };
    await verifyDashboardBackend(backend, release, signal);
    return { ...backend, release };
}
