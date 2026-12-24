import { createServer } from "node:http";
import { appendFileSync, existsSync, writeFileSync } from "node:fs";
import { randomBytes } from "node:crypto";

const bytes = randomBytes(12 * 1024 * 1024 + 113);
writeFileSync("source.bin", bytes);

const server = createServer((req, res) => {
    const restarted = existsSync("restart");
    const range = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range || "");
    const partial = range && req.url !== "/whole.bin";
    const start = partial ? Number(range[1]) : 0;
    const end = partial && range[2] ? Number(range[2]) : bytes.length - 1;
    const changed = restarted && req.url === "/changed.bin";
    appendFileSync("requests.csv", [req.url, restarted, start, end, partial ? 206 : 200].join(",") + "\n");
    // Hold the tail so the process can be interrupted at a real checkpoint.
    if (!restarted && start >= 4194304) return;
    res.setHeader("ETag", changed ? '"revision-2"' : '"revision-1"');
    res.setHeader("Content-Length", end - start + 1);
    if (partial) {
        res.statusCode = 206;
        res.setHeader("Content-Range", "bytes " + start + "-" + end + "/" + bytes.length);
    }
    res.end(bytes.subarray(start, end + 1));
});
server.listen(0, "127.0.0.1", () => writeFileSync("port", String(server.address().port)));
