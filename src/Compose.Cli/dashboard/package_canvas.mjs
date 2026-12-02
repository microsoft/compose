// Copyright (C) Microsoft. All rights reserved.
// Packages the same frontend build for direct and plugin canvas installations.

import { createHash } from "node:crypto";
import { execFileSync } from "node:child_process";
import { mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const root = new URL("../../../", import.meta.url);
const extensionPath = ".github/plugin/compose/extensions/compose";
let check = false;
let gitRef;
let requestedVersion;
let requestedCliVersion;
for (let index = 2; index < process.argv.length; index++) {
    const argument = process.argv[index];
    if (argument === "--check") check = true;
    else if (argument === "--git-ref" || argument === "--version" || argument === "--cli-version") {
        const value = process.argv[++index];
        if (!value || value.startsWith("--")) throw new Error(`${argument} requires a value.`);
        if (argument === "--git-ref") gitRef = value;
        else if (argument === "--version") requestedVersion = value;
        else requestedCliVersion = value;
    }
    else throw new Error(`Unsupported argument ${argument}.`);
}
if (gitRef !== undefined && !check) throw new Error("--git-ref is supported only with --check.");

function readGit(args) {
    return execFileSync("git", args, {
        cwd: fileURLToPath(root),
        maxBuffer: 16 * 1024 * 1024,
        stdio: ["ignore", "pipe", "pipe"],
    });
}

/** Reads bytes from the working tree, index, or an exact pushed revision. */
async function readBytes(path) {
    return gitRef === undefined ? await readFile(new URL(path, root))
        : readGit(["show", "--no-textconv", "--end-of-options", `${gitRef === ":" ? "" : gitRef}:${path}`]);
}

async function readText(path) {
    return (await readBytes(path)).toString("utf8").replace(/\r\n/g, "\n");
}

/** Uses the inspected revision's packager and module inventory without loading build dependencies. */
async function checkRevision() {
    if (gitRef !== ":") gitRef = readGit(["rev-parse", "--verify", "--end-of-options", `${gitRef}^{commit}`]).toString().trim();
    const dashboardPath = "src/Compose.Cli/dashboard";
    const paths = readGit(gitRef === ":"
        ? ["ls-files", "--cached", "-z", "--", dashboardPath]
        : ["ls-tree", "-rz", "--name-only", gitRef, "--", dashboardPath]).toString().split("\0");
    const snapshot = await mkdtemp(join(tmpdir(), "compose-canvas-check-"));
    try {
        await mkdir(join(snapshot, dashboardPath), { recursive: true });
        for (const path of paths) {
            if (path.startsWith(`${dashboardPath}/`) && path.endsWith(".mjs")
                && !path.slice(dashboardPath.length + 1).includes("/")) {
                await writeFile(join(snapshot, path), await readBytes(path));
            }
        }
        const args = ["--check", "--git-ref", gitRef];
        if (requestedVersion !== undefined) args.push("--version", requestedVersion);
        if (requestedCliVersion !== undefined) args.push("--cli-version", requestedCliVersion);
        const packager = pathToFileURL(join(snapshot, dashboardPath, "package_canvas.mjs"));
        execFileSync(process.execPath, ["--input-type=module", "-", ...args], {
            cwd: fileURLToPath(root),
            env: {
                ...process.env,
                GIT_DIR: readGit(["rev-parse", "--absolute-git-dir"]).toString().trim(),
                GIT_WORK_TREE: fileURLToPath(root),
                ...(process.env.GIT_INDEX_FILE
                    ? { GIT_INDEX_FILE: resolve(fileURLToPath(root), process.env.GIT_INDEX_FILE) } : {}),
            },
            input: `await import(${JSON.stringify(packager.href)});`,
            stdio: ["pipe", "inherit", "inherit"],
        });
    }
    finally {
        await rm(snapshot, { recursive: true, force: true });
    }
}

async function packageCanvas() {
    const plugin = JSON.parse(await readText(".github/plugin/compose/plugin.json"));
    const version = JSON.parse(await readText("version.json"));
    const expectedVersion = requestedVersion ?? `${version.major}.${version.minor}.${version.patch}`;
    if (!/^\d+\.\d+\.\d+$/.test(expectedVersion)) throw new Error("Compose release version must use major.minor.patch.");
    if (plugin.version !== expectedVersion) throw new Error("Synchronize the Compose plugin version before packaging its canvas.");
    const previousRelease = JSON.parse(await readText(`${extensionPath}/copilot-extension.json`));
    const cliVersion = requestedCliVersion
        ?? (previousRelease.releaseVersion === expectedVersion ? previousRelease.cliVersion : null) ?? expectedVersion;
    if (!/^\d+\.\d+\.\d+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$/.test(cliVersion)
        || cliVersion.split("-")[0] !== expectedVersion) {
        throw new Error("The required CLI package version must match the canvas release.");
    }
    const files = ["index.html", "styles.css", "app.js", "bootstrap.js"];
    const contents = await Promise.all(files.map(async file => {
        let text = await readText(`src/Compose.Cli/dashboard/${file}`);
        if (file === "bootstrap.js") {
            const versionAssignment = /root\.dataset\.dashboardVersion = "[^"]*";/;
            if (!versionAssignment.test(text)) throw new Error("Dashboard bootstrap is missing its frontend version.");
            text = text.replace(versionAssignment, `root.dataset.dashboardVersion = "${expectedVersion}";`);
        }
        return Buffer.from(text);
    }));
    const assets = new Map(files.map((file, index) => {
        const warning = `Generated distribution copy of src/Compose.Cli/dashboard/${file}. Do not edit here. Run npm run build --prefix src/Compose.Cli/dashboard.`;
        if (file === "index.html") {
            return [file, Buffer.from(contents[index].toString("utf8")
                .replace(/^(<!doctype html>)/i, `$1\n<!-- ${warning} -->`))];
        }
        if (file === "styles.css") return [file, Buffer.concat([Buffer.from(`/* ${warning} */\n`), contents[index]])];
        return [file, contents[index]];
    }));
    const assetVersion = createHash("sha256");
    for (const bytes of assets.values()) assetVersion.update(bytes);
    assetVersion.update(await readBytes(`${extensionPath}/runtime.mjs`));
    assetVersion.update(await readBytes(`${extensionPath}/THIRD_PARTY_NOTICES.txt`));
    const license = await readBytes("LICENSE");
    assetVersion.update(license);
    const outputs = new Map([...assets].map(([file, bytes]) => [`${extensionPath}/assets/${file}`, bytes]));
    outputs.set(".github/plugin/compose/LICENSE", license);
    outputs.set(`${extensionPath}/LICENSE`, license);
    outputs.set("src/Compose.Cli/dashboard/bootstrap.js", assets.get("bootstrap.js"));
    // Copilot's installer format uses version 1; releaseVersion is the Compose release.
    outputs.set(`${extensionPath}/copilot-extension.json`, Buffer.from(JSON.stringify({
        name: plugin.name,
        version: 1,
        releaseVersion: expectedVersion,
        cliVersion,
        assetHash: assetVersion.digest("hex"),
    }, null, 2) + "\n"));
    if (check) {
        for (const [path, bytes] of outputs) {
            if (!Buffer.from(await readText(path)).equals(bytes)) {
                throw new Error(`${path} is stale. Run npm run build --prefix src/Compose.Cli/dashboard.`);
            }
        }
    }
    else {
        await mkdir(new URL(`${extensionPath}/assets/`, root), { recursive: true });
        for (const [path, bytes] of outputs) await writeFile(new URL(path, root), bytes);
    }
}

if (gitRef !== undefined && process.argv[1] === fileURLToPath(import.meta.url)) await checkRevision();
else await packageCanvas();
