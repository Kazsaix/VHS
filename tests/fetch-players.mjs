// Downloads the third-party video players used by the end-to-end tests into tests/vendor/.
//
// Test-only: none of this ships in the extension. Each package is pinned to an exact
// version and its npm tarball must match the pinned SHA-512 (the registry's "integrity"),
// and only the prebuilt browser files are extracted. No npm install, no install scripts,
// no transitive dependencies.
//
//   node tests/fetch-players.mjs

import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import zlib from "node:zlib";

const vendor = path.join(import.meta.dirname, "vendor");

const packages = [
  {
    name: "video.js", version: "8.24.1", dir: "videojs",
    integrity: "sha512-Qh2WxVyiw6BEvpS95KCoZM8wt10r2iDvembOjHPftVcxY4QR53WVTDQlJEuI1J46Yo9Zw+6rRDIe62C+J+edfQ==",
    files: ["dist/video.min.js", "dist/video-js.min.css"],
  },
  {
    name: "plyr", version: "3.8.5", dir: "plyr",
    integrity: "sha512-SqGU1s76fq4lI8ABYhi1uxwrcLGYqmyiMazFAUIOQKKwt6S7FfflEMljLaM3SV8HUUb1KdZ04FY/SNFRpPZHUw==",
    files: ["dist/plyr.min.js", "dist/plyr.css", "dist/plyr.svg"],
  },
  {
    name: "mediaelement", version: "7.1.0", dir: "mediaelement",
    integrity: "sha512-EdvcgY5jXfo5eNfi4TRLxyeyi5CdGYp4CX/rNJUFQ0xsXU+FsAjut0GoupH7H6spXya/8WJolyA+aLGxOJnrYQ==",
    files: ["build/mediaelement-and-player.min.js", "build/mediaelementplayer.min.css", "build/mejs-controls.svg"],
  },
  {
    name: "@clappr/player", version: "0.14.11", dir: "clappr",
    integrity: "sha512-Qx7UH1sxvI71jVzjAZv65dMUkBIDbJBO5NgpqzkEdqIbKUejMU4rXeBHDAbo1Nxct+HW0lHVZ1tAvlNRXT6V6g==",
    files: ["dist/clappr.min.js"],
  },
  {
    name: "media-chrome", version: "4.19.5", dir: "media-chrome",
    integrity: "sha512-iMn1PJsQrgkgBoKLkxVKiaO9c57y84rVqQzN84IXpPvVR9t62bgqVB1nKhuDND1Y1POKhSJLHXfH2+ESX0C1yg==",
    files: ["dist/iife/all.js"],
  },
];

/// Minimal tar reader (npm tarballs are plain ustar with regular files).
function* untar(buf) {
  for (let off = 0; off + 512 <= buf.length; ) {
    const header = buf.subarray(off, off + 512);
    if (header.every((b) => b === 0)) return;
    const str = (a, b) => header.subarray(a, b).toString("utf8").replace(/\0.*$/s, "");
    const name = (str(345, 500) ? str(345, 500) + "/" : "") + str(0, 100);
    const size = parseInt(str(124, 136).trim() || "0", 8);
    const type = String.fromCharCode(header[156] || 48);
    off += 512;
    if (type === "0") yield [name, buf.subarray(off, off + size)];
    off += Math.ceil(size / 512) * 512;
  }
}

for (const pkg of packages) {
  const outDir = path.join(vendor, pkg.dir);
  const stamp = path.join(outDir, ".version");
  if (fs.existsSync(stamp) && fs.readFileSync(stamp, "utf8") === `${pkg.name}@${pkg.version} ${pkg.integrity}`) {
    console.log(`ok       ${pkg.name}@${pkg.version} (cached)`);
    continue;
  }
  const base = pkg.name.split("/").pop();
  const url = `https://registry.npmjs.org/${pkg.name}/-/${base}-${pkg.version}.tgz`;
  const res = await fetch(url);
  if (!res.ok) throw new Error(`${url}: HTTP ${res.status}`);
  const tgz = Buffer.from(await res.arrayBuffer());
  const actual = "sha512-" + crypto.createHash("sha512").update(tgz).digest("base64");
  if (actual !== pkg.integrity) throw new Error(`${pkg.name}@${pkg.version}: integrity mismatch\n  expected ${pkg.integrity}\n  got      ${actual}`);

  const wanted = new Map(pkg.files.map((f) => [`package/${f}`, path.basename(f)]));
  fs.rmSync(outDir, { recursive: true, force: true });
  fs.mkdirSync(outDir, { recursive: true });
  for (const [name, data] of untar(zlib.gunzipSync(tgz))) {
    if (wanted.has(name)) {
      fs.writeFileSync(path.join(outDir, wanted.get(name)), data);
      wanted.delete(name);
    }
  }
  if (wanted.size) throw new Error(`${pkg.name}: missing ${[...wanted.keys()].join(", ")}`);
  fs.writeFileSync(stamp, `${pkg.name}@${pkg.version} ${pkg.integrity}`);
  console.log(`fetched  ${pkg.name}@${pkg.version} (integrity verified)`);
}
