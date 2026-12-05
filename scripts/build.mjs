// Build script: F# --(Fable)--> ES modules --(esbuild)--> one readable script per entry point,
// then per-browser manifests in dist/chrome and dist/firefox.
//
//   node scripts/build.mjs             build both browsers
//   node scripts/build.mjs --package   also write dist/videohelpers-<browser>-<version>.zip
//   node scripts/build.mjs --no-fable  skip the Fable step (reuse build/fable)

import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import zlib from "node:zlib";
import { build } from "esbuild";

const root = path.resolve(import.meta.dirname, "..");
const fableOut = path.join(root, "build", "fable");
const bundleOut = path.join(root, "build", "bundle");
const dist = path.join(root, "dist");
const args = new Set(process.argv.slice(2));

// Fable module -> output file name in the extension.
const entries = {
  content: "Content.js",
  background: "Background.js",
  popup: "Popup.js",
  options: "Options.js",
};

function run(cmd, cmdArgs) {
  console.log(`> ${cmd} ${cmdArgs.join(" ")}`);
  execFileSync(cmd, cmdArgs, { cwd: root, stdio: "inherit" });
}

// 1. F# -> JavaScript
if (!args.has("--no-fable")) {
  const dotnet = process.env.DOTNET ?? "dotnet";
  run(dotnet, ["tool", "restore"]);
  run(dotnet, ["fable", "src/VideoHelper.fsproj", "--outDir", fableOut]);
}

// 2. Bundle each entry point into a classic script. Not minified, so the shipped
//    code stays easy to read and audit.
fs.rmSync(bundleOut, { recursive: true, force: true });
await build({
  entryPoints: Object.fromEntries(
    Object.entries(entries).map(([name, file]) => [name, path.join(fableOut, file)]),
  ),
  outdir: bundleOut,
  bundle: true,
  format: "iife",
  platform: "browser",
  target: ["chrome120", "firefox140"],
  minify: false,
  legalComments: "none",
  charset: "utf8",
  logLevel: "info",
});

// 3. Assemble each browser's folder.
const baseManifest = JSON.parse(fs.readFileSync(path.join(root, "static", "manifest.json"), "utf8"));

const manifests = {
  chrome() {
    const m = structuredClone(baseManifest);
    m.background = { service_worker: "background.js" };
    delete m.browser_specific_settings;
    return m;
  },
  firefox() {
    const m = structuredClone(baseManifest);
    m.background = { scripts: ["background.js"] };
    return m;
  },
};

for (const [browser, makeManifest] of Object.entries(manifests)) {
  const out = path.join(dist, browser);
  fs.rmSync(out, { recursive: true, force: true });
  fs.cpSync(path.join(root, "static"), out, { recursive: true, filter: (src) => !src.endsWith("manifest.json") });
  for (const name of Object.keys(entries)) {
    fs.copyFileSync(path.join(bundleOut, `${name}.js`), path.join(out, `${name}.js`));
  }
  fs.writeFileSync(path.join(out, "manifest.json"), JSON.stringify(makeManifest(), null, 2) + "\n");
  console.log(`built ${path.relative(root, out)}`);

  if (args.has("--package")) {
    const zipPath = path.join(dist, `videohelpers-${browser}-${baseManifest.version}.zip`);
    writeZip(out, zipPath);
    console.log(`packaged ${path.relative(root, zipPath)}`);
  }
}

// Minimal ZIP writer (deflate), so packaging needs no extra dependency.
function writeZip(dir, zipPath) {
  const files = [];
  (function walk(d) {
    for (const e of fs.readdirSync(d, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
      const p = path.join(d, e.name);
      if (e.isDirectory()) walk(p);
      else files.push(p);
    }
  })(dir);

  const local = [];
  const central = [];
  let offset = 0;
  for (const file of files) {
    const name = Buffer.from(path.relative(dir, file).split(path.sep).join("/"));
    const data = fs.readFileSync(file);
    const packed = zlib.deflateRawSync(data, { level: 9 });
    const crc = zlib.crc32(data);
    const header = Buffer.alloc(30);
    header.writeUInt32LE(0x04034b50, 0);
    header.writeUInt16LE(20, 4); // version needed
    header.writeUInt16LE(0x0800, 6); // UTF-8 names
    header.writeUInt16LE(8, 8); // deflate
    header.writeUInt16LE(0, 10); // time
    header.writeUInt16LE(0x21, 12); // date 1980-01-01 (reproducible)
    header.writeUInt32LE(crc, 14);
    header.writeUInt32LE(packed.length, 18);
    header.writeUInt32LE(data.length, 22);
    header.writeUInt16LE(name.length, 26);
    local.push(header, name, packed);

    const entry = Buffer.alloc(46);
    entry.writeUInt32LE(0x02014b50, 0);
    entry.writeUInt16LE(20, 4);
    entry.writeUInt16LE(20, 6);
    entry.writeUInt16LE(0x0800, 8);
    entry.writeUInt16LE(8, 10);
    entry.writeUInt16LE(0, 12);
    entry.writeUInt16LE(0x21, 14);
    entry.writeUInt32LE(crc, 16);
    entry.writeUInt32LE(packed.length, 20);
    entry.writeUInt32LE(data.length, 24);
    entry.writeUInt16LE(name.length, 28);
    entry.writeUInt32LE(offset, 42);
    central.push(entry, name);
    offset += header.length + name.length + packed.length;
  }
  const centralBuf = Buffer.concat(central);
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0);
  end.writeUInt16LE(files.length, 8);
  end.writeUInt16LE(files.length, 10);
  end.writeUInt32LE(centralBuf.length, 12);
  end.writeUInt32LE(offset, 16);
  fs.writeFileSync(zipPath, Buffer.concat([...local, centralBuf, end]));
}
