// Copyright (C) Microsoft. All rights reserved.
// Reads startup preferences without creating or updating a Compose database.

import { readFile } from "node:fs/promises";
import { homedir } from "node:os";
import { dirname, join, resolve } from "node:path";

/** Uses the same workspace settings and path expansion as Compose. */
export async function dashboardDataRoot(workspaceDirectory) {
    let directory = workspaceDirectory;
    let value;
    for (;;) {
        try {
            const settings = JSON.parse(settingsText(await readFile(join(directory, ".compose.settings.json"))));
            value = settings.dataRoot ?? settings.data_root;
            break;
        }
        catch (error) {
            if (error.code !== "ENOENT") throw error;
        }
        const parent = dirname(directory);
        if (parent === directory) break;
        directory = parent;
    }
    if (typeof value !== "string" || !value.trim()) return join(homedir(), ".compose");
    value = value.replace(/%([^%]+)%/g, (match, name) => process.env[name] ?? match);
    if (value.startsWith("~")) value = join(homedir(), value.slice(1).replace(/^[/\\]+/, ""));
    return resolve(workspaceDirectory, value.replaceAll("\\", "/")).trim();
}

/** Matches StreamReader's UTF-8, UTF-16 and UTF-32 byte-order marks. */
function settingsText(bytes) {
    if (bytes.length >= 4 && (bytes.readUInt32LE(0) === 0x0000feff || bytes.readUInt32BE(0) === 0x0000feff)) {
        const littleEndian = bytes.readUInt32LE(0) === 0x0000feff;
        let text = "";
        for (let offset = 4; offset < bytes.length; offset += 4) {
            text += String.fromCodePoint(littleEndian ? bytes.readUInt32LE(offset) : bytes.readUInt32BE(offset));
        }
        return text;
    }
    const encoding = bytes[0] === 0xff && bytes[1] === 0xfe ? "utf-16le"
        : bytes[0] === 0xfe && bytes[1] === 0xff ? "utf-16be" : "utf-8";
    return new TextDecoder(encoding).decode(bytes);
}

/** Uses a short-lived read-only connection; failures do not prevent UI startup. */
async function readPreferences(dataRoot) {
    const databasePath = join(dataRoot, "compose.db");
    const { DatabaseSync } = await import("node:sqlite");
    const database = new DatabaseSync(databasePath, { readOnly: true, timeout: 250 });
    try {
        const metadata = Object.fromEntries(database.prepare(
            "SELECT key, value FROM storage_metadata WHERE key IN ('storage_product', 'storage_version')").all()
            .map(row => [row.key, row.value]));
        if (metadata.storage_product !== "compose" || metadata.storage_version !== "1") {
            throw new Error("The Compose preferences database has unsupported storage metadata.");
        }
        return Object.fromEntries(database.prepare("SELECT key, value_json FROM user_preferences").all()
            .map(row => [row.key, row.value_json]));
    }
    finally {
        database.close();
    }
}

/** Failures keep startup available and remain visible in the existing Health surface. */
export async function dashboardPreferenceBootstrap(options, log) {
    try {
        const dataRoot = options.dataRoot ?? await dashboardDataRoot(options.workspaceDirectory);
        return { rows: await readPreferences(dataRoot) };
    }
    catch (error) {
        const detail = `Startup preferences could not be read: ${error.message}`;
        log(detail);
        return { error: detail };
    }
}
