import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createHash } from "node:crypto";
import { defaults, matches, directUrl } from "../extension/rules.mjs";

const rules = { ...defaults, enabled: true };
const item = {
    id: 1, url: "https://cdn.example.com/test.zip?token=abc",
    state: "in_progress", danger: "safe", filename: "Test.ZIP", totalBytes: 1048576
};

test("both locales and native registration match the extension", () => {
    const read = path => readFileSync(new URL(path, import.meta.url), "utf8");
    const manifest = JSON.parse(read("../extension/manifest.json"));
    const id = createHash("sha256").update(Buffer.from(manifest.key, "base64"))
        .digest("hex").slice(0, 32).replace(/./g, n => String.fromCharCode(97 + parseInt(n, 16)));
    assert.ok(read("../install.ps1").includes("chrome-extension://" + id + "/"));
    assert.ok(read("../NativeHost.cs").includes("chrome-extension://" + id + "/"));
    const locale = lang => Object.keys(JSON.parse(read("../extension/_locales/" + lang + "/messages.json"))).sort();
    assert.deepEqual(locale("en"), locale("zh_CN"));
});

test("manual mode by default, no private, unsafe or non-HTTP downloads", () => {
    assert.equal(matches(item, defaults), false);
    assert.equal(matches(item, rules), true);
    for (const override of [{ incognito: true }, { danger: "file" }, { byExtensionId: "abc" },
        { state: "complete" }, { paused: true }, { url: "blob:https://example.com/a" },
        { url: "https://user:pass@example.com/" }, { finalUrl: "file:///abc" }])
        assert.equal(matches({ ...item, ...override }, rules), false);
    assert.equal(directUrl(item.url + "#secret").href, item.url);
});

test("size, filename and domain filters apply together on both sides of redirects", () => {
    const filter = { enabled: true, minMiB: 1, types: ".zip，tar.gz", domains: "EXAMPLE.com, b.org" };
    assert.equal(matches(item, filter), true);
    assert.equal(matches({ ...item, filename: "file.tar.gz", finalUrl: "https://b.org/path" }, filter), true);
    for (const override of [{ totalBytes: -1 }, { totalBytes: 1048575 }, { filename: "file.zip.exe" },
        { url: "https://attackexample.com/file" }, { finalUrl: "https://third.example.net/file" }])
        assert.equal(matches({ ...item, ...override }, filter), false);
});

test("only a positive native response cancels the original, suggest always runs once", async () => {
    const noop = () => {};
    let listener, reply, received, cancelled = 0;
    globalThis.chrome = {
        runtime: { onInstalled: { addListener: noop }, sendNativeMessage: async (host, message) => {
            received = { host, message };
            if (reply === "error") throw new Error("Missing host");
            return { accepted: reply };
        } },
        downloads: { onDeterminingFilename: { addListener: fn => listener = fn }, cancel: () => cancelled++ },
        storage: { local: { get: async () => rules }, session: { set: noop } },
        contextMenus: { onClicked: { addListener: noop } },
        action: { setBadgeText: noop, setTitle: noop },
        i18n: { getMessage: noop }
    };
    await import("../extension/worker.js");
    for (reply of ["error", false, true]) {
        let count = 0;
        assert.equal(listener(item, () => count++), true);
        await new Promise(resolve => setImmediate(resolve));
        assert.deepEqual(received, { host: "dev.skarledd.kunai", message: { url: item.url } });
        assert.equal(count, 1);
        assert.equal(cancelled, reply === true ? 1 : 0);
    }
});
