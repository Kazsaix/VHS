// End-to-end tests: loads the built extension into a real browser and runs tests/e2e/suite.mjs.
// No dependencies; needs Node 22+ (built-in fetch/WebSocket).
//
//   node tests/fetch-players.mjs      (once: downloads the pinned player libraries)
//   node tests/e2e/run.mjs --browser chromium --exe "<path to msedge/chromium>"
//   node tests/e2e/run.mjs --browser firefox  --exe "<path to firefox>"
//
// Options: --dist <folder> (default dist/chrome or dist/firefox), --shots <folder>
// (default build/e2e-shots). The browser runs headless with a throwaway profile and no
// internet access; only the local test servers are reachable.
//
// --live [--sites <file>]: instead, visit the real pages in tests/live-sites.json (needs
// internet; the throwaway profile means none of your cookies or logins are involved).
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { parseArgs } from "node:util";
import { startServers } from "./server.mjs";
import { runSuite } from "./suite.mjs";
import { runLive } from "./live.mjs";

const { values: args } = parseArgs({
  options: {
    browser: { type: "string" }, exe: { type: "string" }, dist: { type: "string" }, shots: { type: "string" },
    live: { type: "boolean" }, sites: { type: "string" },
  },
});
if (!["chromium", "firefox"].includes(args.browser) || !args.exe) {
  console.error("usage: node tests/e2e/run.mjs --browser chromium|firefox --exe <browser executable> [--dist dir] [--shots dir]");
  process.exit(2);
}

const testsDir = path.resolve(import.meta.dirname, "..");
const root = path.resolve(testsDir, "..");
const dist = path.resolve(args.dist ?? path.join(root, "dist", args.browser === "firefox" ? "firefox" : "chrome"));
const shotsDir = path.resolve(args.shots ?? path.join(root, "build", "e2e-shots"));
if (!fs.existsSync(path.join(dist, "manifest.json"))) { console.error(`no build in ${dist}; run npm run build`); process.exit(2); }
if (!args.live && !fs.existsSync(path.join(testsDir, "vendor"))) { console.error("player libraries missing; run node tests/fetch-players.mjs"); process.exit(2); }
fs.mkdirSync(shotsDir, { recursive: true });

// Copy the extension next to a throwaway profile on the machine's own temp drive.
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), "vh-e2e-"));
const extDir = path.join(tmp, "ext");
fs.cpSync(dist, extDir, { recursive: true });

const servers = await startServers(testsDir);
const { launch } = await import(args.browser === "firefox" ? "./firefox.mjs" : "./chromium.mjs");
let driver, results = [];
try {
  driver = await launch({ exe: args.exe, extDir, tmp, offline: !args.live });
  console.log(`${args.browser}${driver.version ? " " + driver.version : ""} — extension from ${dist}${args.live ? " — LIVE SITES" : ""}\n`);
  results = args.live
    ? await runLive(driver, path.resolve(args.sites ?? path.join(testsDir, "live-sites.json")), shotsDir)
    : await runSuite(driver, { ...servers, shotsDir });
} catch (e) {
  console.error("test run failed:", e);
  results.push({ ok: false });
} finally {
  await driver?.close().catch(() => {});
  servers.close();
  try { fs.rmSync(tmp, { recursive: true, force: true }); } catch {}
}
const failed = results.filter((r) => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} passed${failed ? `, ${failed} FAILED` : ""}. Screenshots: ${shotsDir}`);
process.exit(failed ? 1 : 0);
