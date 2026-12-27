import { createServer } from "node:http";
import { appendFileSync, writeFileSync } from "node:fs";
import { randomBytes } from "node:crypto";

// Only serve synthetic responses. Never forward a test request to the network.
const bytes = randomBytes(4 * 1024 * 1024);
writeFileSync("source.bin", bytes);
const server = createServer((req, res) => {
    const route = req.url;
    const marker = req.headers["x-kunai-test"];
    const header = marker === undefined ? "absent" : marker === "fixture" ? "valid" : "unexpected";
    appendFileSync("proxy.csv", [route, header, Date.now()].join(",") + "\n");
    if (route === "http://origin.invalid/mirror.bin") {
        res.writeHead(403).end();
    } else if (route === "http://backup.invalid/mirror.bin" || route === "http://origin.invalid/bad.bin") {
        res.writeHead(200, { "Content-Length": bytes.length }).end(bytes);
    } else {
        res.writeHead(404).end();
    }
});
server.listen(0, "127.0.0.1", () => writeFileSync("port", String(server.address().port)));
