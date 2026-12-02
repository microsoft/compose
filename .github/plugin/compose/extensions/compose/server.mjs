// Copyright (C) Microsoft. All rights reserved.
// Serves the shared frontend and streams API requests through one local origin.

import { readFile } from "node:fs/promises";
import { createServer, request } from "node:http";
import { pipeline } from "node:stream";
import { connectDashboardBackend, dashboardError, dashboardRelease, resolveDashboardOptions, verifyDashboardBackend } from "./backend.mjs";
import { dashboardPreferenceBootstrap } from "./preferences.mjs";
import { ComposeRuntime, canvasRestartReason } from "./runtime.mjs";

const securityHeaders = {
    "content-security-policy": "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; object-src 'none'",
    "x-content-type-options": "nosniff",
    "referrer-policy": "no-referrer",
};
const assets = new Map([
    ["/assets/styles.css", ["styles.css", "text/css; charset=utf-8"]],
    ["/assets/app.js", ["app.js", "text/javascript; charset=utf-8"]],
    ["/assets/bootstrap.js", ["bootstrap.js", "text/javascript; charset=utf-8"]],
]);
const hopHeaders = new Set(["connection", "keep-alive", "proxy-authenticate", "proxy-authorization",
    "te", "trailer", "transfer-encoding", "upgrade"]);

async function requestJson(incoming, allowEmpty = false) {
    let body = "";
    for await (const chunk of incoming) {
        body += chunk;
        if (Buffer.byteLength(body) > 4096) throw new Error("The restart request is too large.");
    }
    return JSON.parse(body || (allowEmpty ? "{}" : body));
}

function htmlAttribute(value) {
    return value.replaceAll("&", "&amp;").replaceAll('"', "&quot;")
        .replaceAll("<", "&lt;").replaceAll(">", "&gt;");
}

/** Preserves content encodings and action headers but excludes transport/control headers. */
function proxyHeaders(headers) {
    const excluded = new Set([...hopHeaders, ...String(headers.connection ?? "").split(",").map(value => value.trim().toLowerCase())]);
    const result = {};
    for (const [name, value] of Object.entries(headers)) {
        if (!excluded.has(name) && name !== "host" && name !== "x-compose-dashboard-token") result[name] = value;
    }
    return result;
}

/** Keeps errors explicit, including failures after a streaming response has begun. */
function failResponse(response, error, log) {
    log(`Compose canvas request failed: ${error.message}`);
    if (response.destroyed) return;
    if (response.headersSent) {
        response.destroy(error);
        return;
    }
    response.writeHead(502, { ...securityHeaders, "content-type": "application/json; charset=utf-8" });
    response.end(JSON.stringify({ error: error.code ?? "compose_proxy_failed", message: error.message }));
}

/** Streams bodies without buffering diffs, compressed responses, or SSE events. */
function proxyApi(incoming, outgoing, backend, log, onUnavailable) {
    const upstream = request(new URL(incoming.url, backend.url), {
        method: incoming.method,
        headers: proxyHeaders(incoming.headers),
    });
    upstream.on("error", error => {
        if (incoming.aborted || outgoing.destroyed) return;
        onUnavailable(error);
        failResponse(outgoing, error, log);
    });
    upstream.on("response", response => {
        outgoing.writeHead(response.statusCode, { ...proxyHeaders(response.headers), ...securityHeaders });
        pipeline(response, outgoing, error => {
            if (error && !outgoing.destroyed) failResponse(outgoing, error, log);
        });
    });
    const cancel = () => upstream.destroy();
    incoming.on("aborted", cancel);
    outgoing.on("close", cancel);
    pipeline(incoming, upstream, error => {
        if (error && !incoming.aborted && !outgoing.destroyed) failResponse(outgoing, error, log);
    });
}

/** Starts one loopback host; closing it never shuts down the shared .NET server. */
export async function startDashboardHost(options, log = message => process.stderr.write(`${message}\n`)) {
    const release = await dashboardRelease();
    const runtime = new ComposeRuntime({
        workspaceDirectory: options.workspaceDirectory,
        cliPath: options.cliPath,
        canvasVersion: release.version,
        cliVersion: release.cliVersion,
        log,
    });
    const template = await readFile(new URL("./assets/index.html", import.meta.url), "utf8");
    const html = template
        .replace("<body ", '<body data-dashboard-canvas="true" ')
        .replaceAll("{{ASSET_VERSION}}", release.assetVersion)
        .replaceAll("{{HAS_TRANSFORMS}}", "unavailable")
        .replaceAll("{{HORIZONTAL_NAVIGATION}}", "false");
    const content = new Map();
    for (const [path, [file, type]] of assets) {
        content.set(path, { bytes: await readFile(new URL(`./assets/${file}`, import.meta.url)), type });
    }
    let backend = null;
    let state = "connecting";
    let failure = null;
    let connecting = null;
    let closed = false;
    let connectionController = null;
    let runtimeOperation = null;
    let operationController = null;
    const runtimeClients = new Set();
    /** Keeps connection failures visible without preventing the frontend from opening. */
    const unavailable = error => {
        if (closed) return;
        backend = null;
        state = "unavailable";
        failure = {
            code: typeof error.code === "string" ? error.code : "compose_backend_unavailable",
            message: error.message,
            ...(typeof error.cliVersion === "string" ? { cliVersion: error.cliVersion } : {}),
        };
        log(`Compose canvas connection failed: ${error.message}`);
    };
    const snapshot = () => ({
        state,
        error: failure,
        version: release.version,
        backendUrl: backend?.url.href ?? null,
        workspaceDirectory: options.workspaceDirectory,
        runtime: {
            ...runtime.status(),
            restartReason: !backend && runtime.status().selection ? canvasRestartReason(failure?.code) : null,
            inFlight: Boolean(runtimeOperation),
        },
    });
    const publishRuntime = () => {
        const event = `data: ${JSON.stringify(snapshot())}\n\n`;
        for (const response of runtimeClients) {
            if (!response.destroyed && !response.writableEnded) response.write(event);
        }
    };
    const unsubscribeRuntime = runtime.subscribe(publishRuntime);

    /** Routine retries never replace a backend or repeat a cancelled connection. */
    const reconnect = ({ allowServerReplacement = false, force = false, signal: operationSignal } = {}) => {
        if (closed) return Promise.resolve(snapshot());
        if (!allowServerReplacement && (runtimeOperation && !operationSignal || canvasRestartReason(failure?.code))) {
            return Promise.resolve(snapshot());
        }
        if (connecting) return connecting.then(() => allowServerReplacement
            ? reconnect({ allowServerReplacement, force, signal: operationSignal }) : snapshot());
        state = "connecting";
        failure = null;
        backend = null;
        connectionController = new AbortController();
        const signal = operationSignal
            ? AbortSignal.any([connectionController.signal, operationSignal]) : connectionController.signal;
        connecting = Promise.resolve().then(() => {
            signal.throwIfAborted();
            return connectDashboardBackend(options, runtime, signal, allowServerReplacement, force);
        })
            .then(result => {
                if (closed) return;
                signal.throwIfAborted();
                backend = result;
                state = "ready";
            })
            .catch(error => unavailable(signal.aborted
                ? dashboardError("compose_connection_cancelled", "The connection to the Compose backend was cancelled")
                : error))
            .finally(() => { connecting = null; publishRuntime(); });
        return connecting.then(snapshot);
    };
    const runRuntimeOperation = run => {
        operationController = new AbortController();
        const signal = operationController.signal;
        runtimeOperation = Promise.resolve().then(() => run(signal))
            .catch(error => {
                if (!signal.aborted) unavailable(error);
                else {
                    if (runtime.status().selection) {
                        unavailable(dashboardError("compose_connection_cancelled", "The connection to the Compose backend was cancelled"));
                    }
                    log("Compose runtime operation cancelled.");
                }
            }).finally(() => {
                runtimeOperation = null;
                operationController = null;
                publishRuntime();
            });
        publishRuntime();
    };
    const status = async () => {
        const current = backend;
        if (current) {
            try { await verifyDashboardBackend(current, release, connectionController?.signal); }
            catch (error) { if (backend === current) unavailable(error); }
        }
        return snapshot();
    };
    const useCliPath = async cliPath => {
        const resolved = await resolveDashboardOptions({ ...options, cliPath });
        if (runtimeOperation) throw dashboardError("compose_cli_busy", "A Compose connection operation is already in progress.");
        runRuntimeOperation(async signal => {
            connectionController?.abort();
            if (connecting) await connecting;
            signal.throwIfAborted();
            runtime.setCliPath(resolved.cliPath);
            options.cliPath = resolved.cliPath;
            failure = null;
            await reconnect({ signal });
        });
        await runtimeOperation;
        if (!runtime.status().selection) {
            throw dashboardError(failure?.code ?? "compose_cli_failed",
                failure?.message ?? "The Compose executable could not be verified.");
        }
        return { url: url.href, ...await status() };
    };
    const writeConnection = (response, value) => {
        if (response.destroyed) return;
        response.writeHead(200, { ...securityHeaders, "content-type": "application/json; charset=utf-8", "cache-control": "no-store" });
        response.end(JSON.stringify(value));
    };
    let url;
    const server = createServer((incoming, outgoing) => {
        outgoing.on("error", error => log(`Compose canvas response failed: ${error.message}`));
        if (incoming.headers.host !== url.host
            || incoming.headers.origin && incoming.headers.origin !== url.origin
            || !incoming.url?.startsWith("/") || incoming.url.startsWith("//")) {
            outgoing.writeHead(403, securityHeaders);
            outgoing.end("Only same-origin loopback dashboard requests are allowed.");
            return;
        }
        const path = new URL(incoming.url, url).pathname;
        if (path === "/api/canvas/runtime-events" && incoming.method === "GET") {
            outgoing.writeHead(200, {
                ...securityHeaders, "content-type": "text/event-stream",
                "cache-control": "no-store", Connection: "keep-alive",
            });
            runtimeClients.add(outgoing);
            outgoing.write(`data: ${JSON.stringify(snapshot())}\n\n`);
            const heartbeat = setInterval(() => outgoing.write(": keep-alive\n\n"), 15000);
            outgoing.on("close", () => { clearInterval(heartbeat); runtimeClients.delete(outgoing); });
            return;
        }
        if (path === "/api/canvas/restart" && incoming.method === "POST") {
            const action = incoming.headers["x-compose-dashboard-action"];
            const forceAction = action === "force-restart-compose-runtime";
            if (action !== "restart-compose-runtime" && !forceAction) {
                outgoing.writeHead(403, securityHeaders);
                outgoing.end("The restart action header is required.");
                return;
            }
            void (async () => {
                const input = await requestJson(incoming, true);
                if (!input || typeof input !== "object" || Array.isArray(input)) {
                    throw dashboardError("compose_restart_input_invalid", "Restart requires a JSON object");
                }
                const force = input.force === true;
                if (input.force !== undefined && typeof input.force !== "boolean"
                    || force !== forceAction || force && snapshot().runtime.restartReason !== "active") {
                    throw dashboardError("compose_force_confirmation_required", "Force restart requires confirmation of an active-transform warning");
                }
                if (runtimeOperation || !snapshot().runtime.restartReason) {
                    throw dashboardError("compose_restart_unavailable", "The Compose backend cannot be restarted in its current state");
                }
                runRuntimeOperation(signal => reconnect({ allowServerReplacement: true, force, signal }));
                writeConnection(outgoing, snapshot());
            })().catch(error => failResponse(outgoing, error, log));
            return;
        }
        if (path === "/api/canvas/connection" && incoming.method === "GET") {
            Promise.resolve(runtimeOperation ? null : connecting).then(status)
                .then(value => writeConnection(outgoing, value)).catch(error => failResponse(outgoing, error, log));
            return;
        }
        if (path === "/api/canvas/reconnect" && incoming.method === "POST") {
            if (incoming.headers["x-compose-dashboard-action"] !== "reconnect-dashboard") {
                outgoing.writeHead(403, securityHeaders);
                outgoing.end("The dashboard reconnect action header is required.");
                return;
            }
            void reconnect();
            writeConnection(outgoing, snapshot());
            return;
        }
        if (path.startsWith("/api/canvas/")) {
            outgoing.writeHead(405, securityHeaders);
            outgoing.end("method not allowed");
            return;
        }
        if (path.startsWith("/api/")) {
            if (!backend || state !== "ready") {
                outgoing.writeHead(503, { ...securityHeaders, "content-type": "application/json; charset=utf-8" });
                outgoing.end(JSON.stringify({
                    error: "compose_backend_unavailable",
                    message: failure?.message ?? "Connecting to the Compose backend.",
                }));
            }
            else {
                const current = backend;
                proxyApi(incoming, outgoing, current, log, error => {
                    error.code = "compose_backend_unavailable";
                    if (backend === current) unavailable(error);
                });
            }
            return;
        }
        if (incoming.method !== "GET" && incoming.method !== "HEAD") {
            outgoing.writeHead(405, { ...securityHeaders, Allow: "GET, HEAD" });
            outgoing.end("method not allowed");
            return;
        }
        if (path === "/") {
            dashboardPreferenceBootstrap(options, log).then(bootstrap => {
                if (outgoing.destroyed) return;
                const page = html.replaceAll("{{PREFERENCES_BOOTSTRAP}}", htmlAttribute(JSON.stringify(bootstrap)));
                outgoing.writeHead(200, { ...securityHeaders, "content-type": "text/html; charset=utf-8", "cache-control": "no-cache" });
                outgoing.end(incoming.method === "HEAD" ? undefined : page);
            }).catch(error => failResponse(outgoing, error, log));
            return;
        }
        const asset = content.get(path);
        if (asset) {
            outgoing.writeHead(200, { ...securityHeaders, "content-type": asset.type, "cache-control": "no-cache" });
            outgoing.end(incoming.method === "HEAD" ? undefined : asset.bytes);
            return;
        }
        outgoing.writeHead(404, securityHeaders);
        outgoing.end("not found");
    });
    await new Promise((resolve, reject) => {
        server.once("error", reject);
        server.listen(0, "127.0.0.1", () => {
            url = new URL(`http://127.0.0.1:${server.address().port}/`);
            server.removeListener("error", reject);
            resolve();
        });
    });
    server.on("error", error => log(`Compose canvas server failed: ${error.message}`));
    void reconnect();
    return {
        url: url.href,
        options,
        runtime,
        useCliPath,
        status: async () => ({ url: url.href, ...await status() }),
        reconnect: async () => ({ url: url.href, ...await reconnect() }),
        close: () => new Promise((resolve, reject) => {
            closed = true;
            connectionController?.abort();
            operationController?.abort();
            unsubscribeRuntime();
            for (const response of runtimeClients) response.end();
            runtimeClients.clear();
            server.close(error => {
                if (error) reject(error);
                else runtime.close().then(resolve, reject);
            });
            server.closeAllConnections();
        }),
    };
}
