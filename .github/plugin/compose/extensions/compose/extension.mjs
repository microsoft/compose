// Copyright (C) Microsoft. All rights reserved.
// Registers the shared Compose frontend without duplicating backend operations.

import { joinSession, createCanvas, CanvasError } from "@github/copilot-sdk/extension";
import { resolveDashboardOptions } from "./backend.mjs";
import { startDashboardHost } from "./server.mjs";

/** Pending opens coalesce by panel; all durable data stays in Compose databases. */
const instances = new Map();

/** Converts adapter failures to structured canvas errors. */
function canvasError(error) {
    return new CanvasError(typeof error.code === "string" ? error.code : "compose_canvas_failed", error.message);
}

/** Resolves an already-open instance without creating another backend or server. */
async function instance(instanceId) {
    const pending = instances.get(instanceId);
    if (!pending) throw new CanvasError("compose_canvas_not_open", "Open the Compose canvas first.");
    return pending;
}

await joinSession({
    canvases: [
        createCanvas({
            id: "compose",
            displayName: "Compose",
            description: "Create transforms, review changes, and monitor progress in the Compose dashboard.",
            inputSchema: {
                type: "object",
                additionalProperties: false,
                properties: {
                    workspaceDirectory: { type: "string", minLength: 1, description: "Absolute workspace directory; defaults to the current working directory." },
                    cliPath: { type: "string", minLength: 1, description: "Optional absolute path to an existing Compose executable; otherwise resolve compose from PATH." },
                    route: {
                        type: "string",
                        maxLength: 4096,
                        pattern: "^(home|transform|review|progress|diff|evidence|health)(\\?.*)?$",
                        description: "Dashboard hash route, without #; defaults to Home.",
                    },
                },
            },
            actions: [
                {
                    name: "set_cli_path",
                    description: "Verify and use an existing Compose executable in this canvas, without installation or replacing a shared backend.",
                    inputSchema: {
                        type: "object", additionalProperties: false,
                        properties: { cliPath: { type: "string", minLength: 1, description: "Absolute path to the Compose executable." } },
                        required: ["cliPath"],
                    },
                    handler: async (ctx) => {
                        try {
                            return await (await instance(ctx.instanceId)).useCliPath(ctx.input.cliPath);
                        }
                        catch (error) {
                            throw canvasError(error);
                        }
                    },
                },
                {
                    name: "status",
                    description: "Check this canvas's backend connection and version without changing transform state.",
                    inputSchema: { type: "object", additionalProperties: false, properties: {} },
                    handler: async (ctx) => {
                        try {
                            return await (await instance(ctx.instanceId)).status();
                        }
                        catch (error) {
                            throw canvasError(error);
                        }
                    },
                },
                {
                    name: "reconnect",
                    description: "Reconnect this canvas to its workspace's current Compose backend without replacing or stopping a shared server.",
                    inputSchema: { type: "object", additionalProperties: false, properties: {} },
                    handler: async (ctx) => {
                        try {
                            return await (await instance(ctx.instanceId)).reconnect();
                        }
                        catch (error) {
                            throw canvasError(error);
                        }
                    },
                },
            ],
            open: async (ctx) => {
                let created = false;
                let entry;
                try {
                    const options = await resolveDashboardOptions(ctx.input ?? {});
                    let pending = instances.get(ctx.instanceId);
                    if (!pending) {
                        created = true;
                        pending = startDashboardHost(options);
                        instances.set(ctx.instanceId, pending);
                        pending.catch(() => {
                            if (instances.get(ctx.instanceId) === pending) instances.delete(ctx.instanceId);
                        });
                    }
                    entry = await pending;
                    if (entry.options.workspaceDirectory !== options.workspaceDirectory) {
                        throw new CanvasError("compose_canvas_scope_changed", "Use a new canvas instance for a different workspace.");
                    }
                    if (options.cliPath && entry.options.cliPath !== options.cliPath) await entry.useCliPath(options.cliPath);
                    return {
                        title: "Compose",
                        url: options.route === "home" ? entry.url : `${entry.url}#${options.route}`,
                    };
                }
                catch (error) {
                    if (created && entry) {
                        instances.delete(ctx.instanceId);
                        await entry.close();
                    }
                    throw canvasError(error);
                }
            },
            onClose: async (ctx) => {
                const pending = instances.get(ctx.instanceId);
                if (pending) {
                    instances.delete(ctx.instanceId);
                    await (await pending).close();
                }
            },
        }),
    ],
});
