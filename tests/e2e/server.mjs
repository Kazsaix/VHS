// Local test server: serves tests/fixtures and tests/vendor on two origins (127.0.0.1 and
// localhost, so iframes are cross-origin) plus /clip.webm, a clip the browser records and
// uploads at the start of the run. Media is served with HTTP Range support, like real sites.
import fs from "node:fs";
import http from "node:http";
import path from "node:path";

const types = {
  ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".css": "text/css",
  ".svg": "image/svg+xml", ".webm": "video/webm", ".json": "application/json",
};

export async function startServers(testsDir) {
  let clip = null;

  const handler = (req, res) => {
    const url = new URL(req.url, "http://x");
    if (url.pathname === "/clip.webm") {
      if (req.method === "POST") {
        const chunks = [];
        req.on("data", (c) => chunks.push(c));
        req.on("end", () => { clip = Buffer.concat(chunks); res.writeHead(204).end(); });
        return;
      }
      if (!clip) return res.writeHead(404).end();
      return sendBytes(req, res, clip, types[".webm"]);
    }
    const [, top, ...rest] = url.pathname.split("/");
    if (top !== "fixtures" && top !== "vendor") return res.writeHead(404).end();
    const file = path.join(testsDir, top, ...rest.map(decodeURIComponent));
    if (!file.startsWith(path.join(testsDir, top)) || !fs.existsSync(file) || !fs.statSync(file).isFile())
      return res.writeHead(404).end();
    sendBytes(req, res, fs.readFileSync(file), types[path.extname(file)] ?? "application/octet-stream");
  };

  const listen = (host) => new Promise((resolve) => {
    const s = http.createServer(handler);
    s.listen(0, host, () => resolve(s));
  });
  const s1 = await listen("127.0.0.1");
  const s2 = await listen("127.0.0.1");
  return {
    origin1: `http://127.0.0.1:${s1.address().port}`,
    origin2: `http://localhost:${s2.address().port}`,
    close: () => { s1.close(); s2.close(); s1.closeAllConnections?.(); s2.closeAllConnections?.(); },
  };
}

function sendBytes(req, res, data, type) {
  const range = /^bytes=(\d*)-(\d*)$/.exec(req.headers.range ?? "");
  const headers = { "content-type": type, "accept-ranges": "bytes", "cache-control": "no-store" };
  if (!range) {
    res.writeHead(200, { ...headers, "content-length": data.length });
    return res.end(data);
  }
  const start = range[1] ? +range[1] : Math.max(0, data.length - +range[2]);
  const end = range[1] && range[2] ? Math.min(+range[2], data.length - 1) : data.length - 1;
  if (start > end || start >= data.length) {
    res.writeHead(416, { "content-range": `bytes */${data.length}` });
    return res.end();
  }
  res.writeHead(206, { ...headers, "content-length": end - start + 1, "content-range": `bytes ${start}-${end}/${data.length}` });
  res.end(data.subarray(start, end + 1));
}
