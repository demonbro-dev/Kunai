// Run by BrowserHandoffTests with a private native host and a synthetic browser session.
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { join } from "node:path";

const host = JSON.parse(readFileSync(join(process.argv[2], "dev.skarledd.kunai.json")));
const url = "https://login.example.test/private/file";
let listener;
let granted = true;
let cancellations = [];
let handoffs = 0;
const noop = () => {};
globalThis.chrome = {
    runtime: {
        onInstalled: { addListener: noop },
        sendNativeMessage(name, message) {
            assert.equal(name, host.name);
            const body = Buffer.from(JSON.stringify(message));
            const size = Buffer.alloc(4);
            size.writeUInt32LE(body.length);
            const reply = execFileSync(host.path, host.allowed_origins, {
                input: Buffer.concat([size, body]), windowsHide: true, timeout: 13000
            });
            assert.equal(reply.readUInt32LE(), reply.length - 4);
            handoffs++;
            return JSON.parse(reply.subarray(4));
        }
    },
    storage: {
        local: { get: async defaults => ({
            ...defaults, enabled: true, shareCookies: true, cookieSites: ["login.example.test"]
        }) },
        session: { set: noop }
    },
    permissions: { contains: async () => granted },
    cookies: { getAll: async query => {
        assert.deepEqual(query, { url });
        return [{ name: "session", value: "test-only" }];
    } },
    downloads: {
        onDeterminingFilename: { addListener: fn => listener = fn },
        cancel: id => cancellations.push(id)
    },
    action: { setBadgeText: noop, setTitle: noop },
    contextMenus: { onClicked: { addListener: noop } },
    i18n: { getMessage: noop }
};

await import("../extension/worker.js");
for (const id of [1, 2, 3]) {
    granted = id !== 3;
    const item = { id, url, danger: "safe", state: "in_progress" };
    await new Promise(resolve => listener(item, resolve));
}
assert.equal(handoffs, 2);
assert.deepEqual(cancellations, [1]);
