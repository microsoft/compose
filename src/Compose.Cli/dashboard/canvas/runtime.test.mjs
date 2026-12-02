// Copyright (C) Microsoft. All rights reserved.

import assert from "node:assert/strict";
import { createServer } from "node:http";
import { chmod, mkdir, mkdtemp, readFile, readdir, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { delimiter, join } from "node:path";
import test from "node:test";
import { ComposeRuntime, cliVersion } from "../../../../.github/plugin/compose/extensions/compose/runtime.mjs";
import { resolveDashboardOptions } from "../../../../.github/plugin/compose/extensions/compose/backend.mjs";
import { startDashboardHost } from "../../../../.github/plugin/compose/extensions/compose/server.mjs";

const release = JSON.parse(await readFile(new URL("../../../../.github/plugin/compose/extensions/compose/copilot-extension.json", import.meta.url)));
const version = release.cliVersion;
const runtimeOptions = { canvasVersion: release.releaseVersion, cliVersion: version, log: () => {} };
const executableTests = { skip: process.platform === "win32" ? "The executable fixture uses a POSIX launcher." : false };

function usePath(t, path) {
  const previous = process.env.PATH;
  process.env.PATH = path;
  t.after(() => {
    if (previous === undefined) delete process.env.PATH;
    else process.env.PATH = previous;
  });
}

async function fixture(t, config = {}) {
  const root = await mkdtemp(join(tmpdir(), "compose-canvas-"));
  t.after(() => rm(root, { recursive: true, force: true }));
  const workspaceDirectory = join(root, "workspace");
  const directory = join(root, "CLI path; literal");
  await mkdir(workspaceDirectory);
  await mkdir(directory);
  await writeFile(join(workspaceDirectory, ".compose.settings.json"), JSON.stringify({ dataRoot: join(root, "data") }));
  const configPath = join(root, "config.json");
  const callsPath = join(root, "calls.jsonl");
  await writeFile(callsPath, "");
  const configure = value => writeFile(configPath, JSON.stringify({ version, help: "--no-replace", ...value }));
  await configure(config);
  const program = join(root, "cli.mjs");
  await writeFile(program, `
import { appendFileSync, readFileSync } from "node:fs";
const args = process.argv.slice(2);
const config = JSON.parse(readFileSync(${JSON.stringify(configPath)}, "utf8"));
appendFileSync(${JSON.stringify(callsPath)}, JSON.stringify(args) + "\\n");
if (config.exit) { process.stderr.write("Fixture execution failed"); process.exit(config.exit); }
if (args[0] === "--version") console.log(config.version);
else if (args.includes("--help")) console.log(config.help);
else if (args[0] === "dashboard" && args[1] === "status") {
  const url = new URL(config.url);
  console.log(JSON.stringify({ running: true, server: {
    host: url.hostname, port: Number(url.port), serverId: config.serverId,
  } }));
}
else if (args[0] === "dashboard" && args[1] === "start") {
  if (config.restart && !args.includes("--force")) {
    const code = args.includes("--no-replace") ? "dashboard_restart_required" : "dashboard_iterations_active";
    process.stderr.write(JSON.stringify({ error: { code, message: code } }));
    process.exit(1);
  }
  console.log(JSON.stringify({ url: config.url, serverId: config.serverId }));
}
else { process.stderr.write("Unexpected fixture command"); process.exit(1); }
`);
  const cliPath = join(directory, "compose");
  const quote = value => `'${value.replaceAll("'", "'\\''")}'`;
  await writeFile(cliPath, `#!/bin/sh\nexec ${quote(process.execPath)} ${quote(program)} "$@"\n`, { mode: 0o700 });
  const calls = async () => (await readFile(callsPath, "utf8")).trim().split("\n").filter(Boolean).map(line => JSON.parse(line));
  const runtime = options => {
    const value = new ComposeRuntime({ ...runtimeOptions, workspaceDirectory, ...options });
    t.after(() => value.close());
    return value;
  };
  return { root, directory, workspaceDirectory, cliPath, configure, calls, runtime };
}

async function backend(t) {
  const health = { serverId: "test-backend", version, supportsProtectedShutdown: true };
  const server = createServer((incoming, outgoing) => {
    if (incoming.url !== "/api/health") { outgoing.writeHead(404); outgoing.end(); return; }
    outgoing.setHeader("content-type", "application/json");
    outgoing.end(JSON.stringify(health));
  });
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  t.after(() => new Promise((resolve, reject) => {
    server.close(error => error ? reject(error) : resolve());
    server.closeAllConnections();
  }));
  return { health, url: `http://127.0.0.1:${server.address().port}/`, serverId: health.serverId };
}

async function waitForState(url, predicate) {
  const controller = new AbortController();
  const response = await fetch(new URL("/api/canvas/runtime-events", url), {
    signal: AbortSignal.any([controller.signal, AbortSignal.timeout(10000)]),
  });
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let text = "";
  try {
    for (;;) {
      const { value, done } = await reader.read();
      assert.equal(done, false, "The canvas event stream closed before the expected state");
      text += decoder.decode(value, { stream: true });
      let end;
      while ((end = text.indexOf("\n\n")) >= 0) {
        const event = text.slice(0, end);
        text = text.slice(end + 2);
        if (!event.startsWith("data: ")) continue;
        const state = JSON.parse(event.slice(6));
        if (predicate(state)) return state;
      }
    }
  }
  finally { controller.abort(); reader.releaseLock(); }
}

test("dashboard and canvas use Compose for product labels", async () => {
  const root = new URL("../../../../.github/plugin/compose/extensions/compose/", import.meta.url);
  const files = ["assets/index.html", "assets/app.js", "extension.mjs", "backend.mjs", "server.mjs", "runtime.mjs", "preferences.mjs"];
  const contents = await Promise.all(files.map(file => readFile(new URL(file, root), "utf8")));
  const [html, , extension] = contents;
  assert.equal(html.match(/<title>([^<]+)<\/title>/)?.[1], "Compose");
  assert.equal(html.match(/<strong>([^<]+)<\/strong>/)?.[1], "Compose");
  assert.ok(html.includes('aria-label="Compose navigation"'));
  assert.ok(html.includes('aria-label="Compose home"'));
  assert.equal(extension.match(/displayName:\s*"([^"]+)"/)?.[1], "Compose");
  assert.equal(extension.match(/title:\s*"([^"]+)"/)?.[1], "Compose");
  for (const [index, content] of contents.entries()) {
    assert.equal(content.includes("Microsoft Compose"), false, files[index]);
  }
  const plugin = JSON.parse(await readFile(new URL("../../../../.github/plugin/compose/plugin.json", import.meta.url), "utf8"));
  const marketplace = JSON.parse(await readFile(new URL("../../../../.github/plugin/marketplace.json", import.meta.url), "utf8"));
  assert.equal(plugin.name, "compose");
  assert.match(plugin.description, /^Compose\b/);
  assert.match(marketplace.metadata.description, /^Compose\b/);
  assert.equal(marketplace.plugins.find(item => item.name === plugin.name)?.description, plugin.description);
});

test("CLI versions retain branding compatibility and prerelease identity", () => {
  assert.equal(cliVersion("Compose.dll : 1.2.3"), "1.2.3");
  assert.equal(cliVersion("Microsoft.Compose.dll : 1.2.3-preview.1+build"), "1.2.3-preview.1");
  assert.equal(cliVersion("1.2.3+build"), "1.2.3");
  assert.throws(() => cliVersion("unknown"), {
    code: "compose_version_invalid",
    message: "Compose did not return a recognizable version",
  });
});

test("canvas options reject relative, empty, and non-string executable paths", async t => {
  const files = await fixture(t);
  for (const cliPath of ["compose", "", 12, null]) {
    await assert.rejects(resolveDashboardOptions({ workspaceDirectory: files.workspaceDirectory, cliPath }),
      { code: "compose_cli_path_invalid" });
  }
  const options = await resolveDashboardOptions({ workspaceDirectory: files.workspaceDirectory, cliPath: files.cliPath });
  assert.equal(options.cliPath, files.cliPath);
});

test("explicit paths take precedence over PATH and are passed without shell interpretation", executableTests, async t => {
  const selected = await fixture(t);
  const other = await fixture(t, { version: "9.9.9" });
  usePath(t, other.directory);
  const runtime = selected.runtime({ cliPath: selected.cliPath });
  const before = await readdir(selected.root, { recursive: true });
  const selection = await runtime.resolve();
  assert.deepEqual(selection, { cliPath: selected.cliPath, version, source: "explicit" });
  assert.deepEqual(await selected.calls(), [["--version"], ["dashboard", "start", "--help"]]);
  assert.deepEqual(await other.calls(), []);
  assert.deepEqual(await readdir(selected.root, { recursive: true }), before);
  assert.equal(runtime.status().phase, "ready");
});

test("PATH resolution shares in-flight verification and reuses the verified path", executableTests, async t => {
  const files = await fixture(t);
  usePath(t, files.directory);
  const runtime = files.runtime();
  const first = runtime.resolve();
  assert.equal(runtime.resolve(), first);
  assert.deepEqual(await first, { cliPath: files.cliPath, version, source: "path" });
  assert.equal((await files.calls()).length, 2);
  process.env.PATH = "";
  assert.deepEqual(await runtime.resolve(), { cliPath: files.cliPath, version, source: "path" });
  assert.equal((await files.calls()).length, 4);
});

test("a missing PATH executable can be replaced with a supplied path without installation", executableTests, async t => {
  const files = await fixture(t);
  usePath(t, "");
  const runtime = files.runtime();
  await assert.rejects(runtime.resolve(), { code: "compose_cli_missing" });
  assert.equal(runtime.status().phase, "missing");
  assert.match(runtime.status().error.message, /absolute executable path/);
  runtime.setCliPath(files.cliPath);
  assert.equal((await runtime.resolve()).source, "explicit");
});

test("an invalid explicit path never falls back to PATH", executableTests, async t => {
  const files = await fixture(t);
  usePath(t, files.directory);
  for (const cliPath of [join(files.root, "missing"), files.directory]) {
    const runtime = files.runtime({ cliPath });
    await assert.rejects(runtime.resolve(), { code: "compose_cli_path_invalid" });
    assert.equal(runtime.status().selection, null);
  }
  await chmod(files.cliPath, 0o600);
  await assert.rejects(files.runtime({ cliPath: files.cliPath }).resolve(), { code: "compose_cli_path_invalid" });
  assert.deepEqual(await files.calls(), []);
});

test("an incompatible first PATH executable is not replaced silently", executableTests, async t => {
  const first = await fixture(t, { version: "9.9.9" });
  const second = await fixture(t);
  usePath(t, [first.directory, second.directory].join(delimiter));
  await assert.rejects(first.runtime().resolve(), { code: "compose_version_mismatch", cliVersion: "9.9.9" });
  assert.deepEqual(await second.calls(), []);
});

for (const [name, config, code] of [
  ["invalid version", { version: "unknown" }, "compose_version_invalid"],
  ["different version", { version: "9.9.9" }, "compose_version_mismatch"],
  ["different prerelease", { version: `${release.releaseVersion}-other.1` }, "compose_version_mismatch"],
  ["unsafe dashboard startup", { help: "dashboard start" }, "compose_cli_incompatible"],
  ["failed command", { exit: 2 }, "compose_cli_failed"],
]) {
  test(`verification reports ${name} without selecting another executable`, executableTests, async t => {
    const files = await fixture(t, config);
    const runtime = files.runtime({ cliPath: files.cliPath });
    await assert.rejects(runtime.resolve(), { code });
    assert.equal(runtime.status().phase, "failed");
    assert.equal(runtime.status().selection, null);
    assert.equal(runtime.status().error.code, code);
  });
}

test("closing the runtime cancels verification and prevents further use", executableTests, async t => {
  const files = await fixture(t);
  const runtime = files.runtime({ cliPath: files.cliPath });
  const pending = runtime.resolve();
  await runtime.close();
  await assert.rejects(pending);
  await assert.rejects(runtime.resolve(), { code: "compose_runtime_closed" });
  assert.throws(() => runtime.setCliPath(files.cliPath), { code: "compose_runtime_closed" });
});

test("a canvas recovers on the same origin when the agent supplies a verified path", executableTests, async t => {
  const service = await backend(t);
  const files = await fixture(t, service);
  usePath(t, "");
  const host = await startDashboardHost(await resolveDashboardOptions({ workspaceDirectory: files.workspaceDirectory }), () => {});
  let closed = false;
  t.after(() => closed ? undefined : host.close());
  assert.equal((await host.reconnect()).error.code, "compose_cli_missing");
  await assert.rejects(host.useCliPath(join(files.root, "missing")), { code: "compose_cli_path_invalid" });
  const connected = await host.useCliPath(files.cliPath);
  assert.equal(connected.state, "ready");
  assert.equal(connected.url, host.url);
  assert.equal(connected.runtime.selection.cliPath, files.cliPath);
  assert.equal(host.options.cliPath, files.cliPath);
  assert.ok((await files.calls()).filter(args => args[1] === "start" && !args.includes("--help"))
    .every(args => args.includes("--no-replace") && !args.includes("--force")));
  for (const path of ["install", "install-plan", "install-cancel"]) {
    assert.equal((await fetch(new URL(`/api/canvas/${path}`, host.url), { method: "POST" })).status, 405);
  }
  assert.equal((await fetch(new URL("/api/canvas/restart", host.url), { method: "POST" })).status, 403);
  assert.equal((await fetch(new URL("/api/canvas/reconnect", host.url), {
    method: "POST", headers: { origin: "https://example.invalid", "x-compose-dashboard-action": "reconnect-dashboard" },
  })).status, 403);
  await host.close();
  closed = true;
  assert.equal((await fetch(new URL("/api/health", service.url))).status, 200);
});

test("reconnect and path selection do not replace a backend; force restart needs the active warning", executableTests, async t => {
  const service = await backend(t);
  const files = await fixture(t, { ...service, restart: true });
  const host = await startDashboardHost(await resolveDashboardOptions({
    workspaceDirectory: files.workspaceDirectory, cliPath: files.cliPath,
  }), () => {});
  t.after(() => host.close());
  const initial = await host.reconnect();
  assert.equal(initial.runtime.restartReason, "required");
  const before = await files.calls();
  await host.reconnect();
  assert.deepEqual(await files.calls(), before);
  assert.equal((await host.useCliPath(files.cliPath)).runtime.restartReason, "required");
  const restart = force => fetch(new URL("/api/canvas/restart", host.url), {
    method: "POST", body: JSON.stringify({ force }),
    headers: { "x-compose-dashboard-action": force ? "force-restart-compose-runtime" : "restart-compose-runtime" },
  });
  assert.equal((await restart(true)).status, 502);
  assert.ok(!(await files.calls()).some(args => args.includes("--force")));
  const active = waitForState(host.url, state => state.runtime.restartReason === "active" && !state.runtime.inFlight);
  assert.equal((await restart(false)).status, 200);
  await active;
  const ready = waitForState(host.url, state => state.state === "ready" && !state.runtime.inFlight);
  assert.equal((await restart(true)).status, 200);
  await ready;
  const calls = await files.calls();
  assert.ok(calls.some(args => args[1] === "status"));
  assert.equal(calls.filter(args => args.includes("--force")).length, 1);
});

for (const [name, change] of [
  ["backend identity changes", { serverId: "different-backend" }],
  ["protected shutdown is unavailable", { supportsProtectedShutdown: false }],
]) {
  test(`force restart is blocked when ${name}`, executableTests, async t => {
    const service = await backend(t);
    const files = await fixture(t, { ...service, restart: true });
    const host = await startDashboardHost(await resolveDashboardOptions({
      workspaceDirectory: files.workspaceDirectory, cliPath: files.cliPath,
    }), () => {});
    t.after(() => host.close());
    await host.reconnect();
    const active = waitForState(host.url, state => state.runtime.restartReason === "active" && !state.runtime.inFlight);
    await fetch(new URL("/api/canvas/restart", host.url), {
      method: "POST", headers: { "x-compose-dashboard-action": "restart-compose-runtime" },
    });
    await active;
    Object.assign(service.health, change);
    const blocked = waitForState(host.url, state =>
      state.error?.code === "dashboard_shutdown_state_unavailable" && !state.runtime.inFlight);
    await fetch(new URL("/api/canvas/restart", host.url), {
      method: "POST", headers: { "x-compose-dashboard-action": "force-restart-compose-runtime" },
      body: JSON.stringify({ force: true }),
    });
    assert.equal((await blocked).runtime.restartReason, "unavailable");
    assert.ok(!(await files.calls()).some(args => args.includes("--force")));
  });
}
