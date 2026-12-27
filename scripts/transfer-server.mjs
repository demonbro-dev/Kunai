import { createServer } from "node:http";
import { appendFileSync, existsSync, writeFileSync } from "node:fs";
import { createHash, randomBytes } from "node:crypto";

const bytes = randomBytes(12 * 1024 * 1024 + 113);
writeFileSync("source.bin", bytes);
const blockSize = 1024 * 1024;
const manifest = [String(blockSize / 1024)];
for (let offset = 0; offset < bytes.length; offset += blockSize) {
    manifest.push(createHash("sha256").update(bytes.subarray(offset, offset + blockSize)).digest("hex"));
}
writeFileSync("blocks.txt", manifest.join("\n"));
let corruptAt = 5 * blockSize;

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
    const payload = bytes.subarray(start, end + 1);
    if (req.url === "/repair.bin" && start <= corruptAt && end >= corruptAt) {
        // Keep the length and ETag intact so only the trusted manifest detects corruption.
        const damaged = Buffer.from(payload);
        damaged[corruptAt - start] ^= 1;
        corruptAt = -1;
        res.end(damaged);
        return;
    }
    res.end(payload);
});
server.listen(0, "127.0.0.1", () => writeFileSync("port", String(server.address().port)));
