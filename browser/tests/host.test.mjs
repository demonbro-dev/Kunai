import test from "node:test";
import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import { readFileSync } from "node:fs";
import { once } from "node:events";
import { createServer } from "node:net";
import { fileURLToPath } from "node:url";

test("native host forwards framed JSON and returns the app's acknowledgement", {
    skip: process.platform !== "win32"
}, async t => {
    const build = new URL("../../artifacts/browser-test/", import.meta.url);
    const installer = new URL("../install.ps1", import.meta.url);
    execFileSync("pwsh.exe", ["-NoProfile", "-File", fileURLToPath(installer), "-BuildOnly",
        fileURLToPath(build)]);
    const manifest = JSON.parse(readFileSync(new URL("dev.skarledd.kunai.json", build)));
    const channel = readFileSync(new URL("channel.txt", build), "utf8");
    const payload = Buffer.from(JSON.stringify({ url: "https://example.org/a?x=1&y=2", cookie: "id=mock" }));
    const frame = Buffer.alloc(4 + payload.length);
    frame.writeUInt32LE(payload.length);
    payload.copy(frame, 4);
    let ack = 0;
    const server = createServer(socket => {
        let received = Buffer.alloc(0);
        socket.on("data", bytes => {
            received = Buffer.concat([received, bytes]);
            if (received.length < frame.length) return;
            assert.deepEqual(received, frame);
            socket.end(Buffer.from([ack]));
        });
    });
    t.after(() => server.close());
    server.listen("\\\\.\\pipe\\Kunai.Browser." + channel);
    await once(server, "listening");
    for (ack of [0, 1]) {
        const host = spawn(manifest.path, manifest.allowed_origins, { windowsHide: true });
        const chunks = [];
        host.stdout.on("data", data => chunks.push(data));
        host.stdin.end(frame);
        const [code] = await once(host, "close");
        assert.equal(code, 0);
        const reply = Buffer.concat(chunks);
        assert.equal(reply.readUInt32LE(), reply.length - 4);
        assert.deepEqual(JSON.parse(reply.subarray(4)), { accepted: !!ack });
    }
});
