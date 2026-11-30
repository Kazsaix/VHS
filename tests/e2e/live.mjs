// Live-site checks (opt-in): the same speed and maximize checks as the offline suite, run on
// real pages from tests/live-sites.json. Sites change, show consent walls or block automated
// browsers, so treat a failure as "look at the screenshot", not automatically as a bug.
import fs from "node:fs";
import path from "node:path";

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

// Which player library wraps the video under test (judged from the video's own ancestors).
const detectPlayer = `(() => {
  const libs = [
    ["JW Player", ".jwplayer", ".jw-controlbar"], ["Video.js", ".video-js", ".vjs-control-bar"],
    ["Plyr", ".plyr", ".plyr__controls"], ["MediaElement.js", ".mejs__container", ".mejs__controls"],
    ["Clappr", "[data-player]", ".media-control"], ["media-chrome", "media-controller", "media-control-bar"],
    ["YouTube", ".html5-video-player", ".ytp-chrome-bottom"], ["Vimeo", ".vp-video-wrapper", ".vp-controls"],
    ["Shaka", ".shaka-video-container", ".shaka-controls-container"], ["Flowplayer", ".flowplayer", ".fp-ui"],
  ];
  const v = window.__liveVideo;
  const up = (el) => el.parentNode instanceof ShadowRoot ? el.parentNode.host : el.parentElement;
  for (const [name, root, controls] of libs) {
    for (let e = v; e; e = up(e)) if (e.matches?.(root)) return { name, root, controls };
  }
  const custom = [];
  for (let e = up(v); e; e = up(e)) if (e.localName.includes("-")) custom.push(e.localName);
  return { name: null, custom };
})()`;

// Largest <video> in the page (including open shadow roots), muted and asked to play.
const startBiggestVideo = `(async () => {
  const all = [];
  const walk = (root) => root.querySelectorAll("*").forEach((el) => { if (el.localName === "video") all.push(el); if (el.shadowRoot) walk(el.shadowRoot); });
  walk(document);
  const area = (v) => { const r = v.getBoundingClientRect(); return r.width * r.height; };
  // Only laid-out videos count: players such as JW Player create <video> elements before sizing them.
  const v = all.filter((x) => area(x) > 0).sort((a, b) => area(b) - area(a))[0];
  if (!v) return null;
  window.__liveVideo = v;
  v.muted = true;
  // play() can stay pending forever if the site holds playback; don't wait more than 3 s.
  await Promise.race([v.play?.().catch(() => {}), new Promise((r) => setTimeout(r, 3000))]);
  return { count: all.length, w: Math.round(v.getBoundingClientRect().width), h: Math.round(v.getBoundingClientRect().height) };
})()`;

const siteTimeoutMs = 120000;

export async function runLive(d, sitesFile, shotsDir) {
  const { sites } = JSON.parse(fs.readFileSync(sitesFile, "utf8"));
  const results = [];
  let group = "";
  const check = (name, ok, detail = "") => {
    results.push({ group, name, ok: !!ok });
    console.log(`  ${ok ? "PASS" : "FAIL"}  ${name}${detail ? "  — " + detail : ""}`);
    return !!ok;
  };
  const note = (text) => console.log(`  NOTE  ${text}`);
  const shot = async (page, name) => fs.writeFileSync(path.join(shotsDir, `${d.name}-live-${name}.png`), await d.screenshot(page));

  for (const site of sites) {
    group = site.name;
    const slug = site.name.toLowerCase().replace(/[^a-z0-9]+/g, "-");
    console.log(`${site.name}  (${site.url})`);
    let page;
    let timer;
    try {
      const timeout = new Promise((_, reject) => (timer = setTimeout(() => reject(new Error("site took over 2 minutes")), siteTimeoutMs)));
      await Promise.race([timeout, (async () => {
      page = await d.open(site.url);
      await sleep(4000);
      if (site.start) {
        await d.eval(page, `document.querySelector(${JSON.stringify(site.start)})?.click()`).catch(() => {});
        await sleep(2000);
      }
      let v = null;
      for (let i = 0; i < 15 && !v; i++) { v = await d.eval(page, startBiggestVideo); if (!v) await sleep(1000); }
      if (!check("page has a <video>", v, v ? `${v.count} video(s), largest ${v.w}x${v.h}` : "none found (closed shadow DOM, canvas, or blocked page)")) {
        await shot(page, `${slug}-no-video`);
        return;
      }
      // Is it really playing? Sites that block automated browsers often leave a black, stalled video.
      // Allow up to 20 s for buffering and pre-roll ads, re-picking the largest video each time
      // (players swap the ad's <video> for the content's).
      let playing = false;
      for (let i = 0; i < 10 && !playing; i++) {
        const t0 = await d.eval(page, "window.__liveVideo.currentTime");
        await sleep(2000);
        playing = (await d.eval(page, "window.__liveVideo.currentTime")) > t0;
        if (!playing) v = (await d.eval(page, startBiggestVideo)) ?? v;
      }
      if (!playing) {
        console.log("  SKIP  video never started playing — the site may block automated browsers or need a click (see screenshot)");
        await shot(page, `${slug}-not-playing`);
        return;
      }
      const lib = await d.eval(page, detectPlayer);
      const found = lib.name ?? (lib.custom.length ? `unknown (custom elements: ${lib.custom.join(" > ")})` : "plain <video>, no known library");
      if (site.expect && lib.name !== site.expect) note(`expected ${site.expect}; video is wrapped by: ${found}`);
      else note(`video is wrapped by: ${found}`);
      const players = lib.name ? [lib] : [];

      check("speed overlay attached", await d.eval(page, `!!window.__liveVideo.parentNode?.querySelector(":scope > video-helper-controller")`));
      const hostExpr = `window.__liveVideo.parentNode?.querySelector(":scope > video-helper-controller")`;
      const liveNow = async () => d.eval(page, `!!${hostExpr}?.hasAttribute("data-live")`);
      const r0 = await d.eval(page, "window.__liveVideo.playbackRate");
      if (site.live) {
        let live = false;
        for (let i = 0; i < 10 && !live; i++) { live = await liveNow(); if (!live) await sleep(1000); }
        check("detected as a live stream", live);
        await d.key(page, "d");
        const r1 = await d.eval(page, "window.__liveVideo.playbackRate");
        check("D leaves a live stream's speed alone", r1 === r0, `${r0} -> ${r1}`);
      } else {
        check("not mistaken for a live stream", !(await liveNow()));
        await d.key(page, "d");
        const r1 = await d.eval(page, "window.__liveVideo.playbackRate");
        check("D speeds up", Math.abs(r1 - Math.round((r0 + 0.1) * 100) / 100) < 1e-6, `${r0} -> ${r1}`);
        await d.key(page, "s");
      }

      await d.toggleMaximize(page);
      await sleep(900);
      if (await d.eval(page, `!!document.querySelector("video-helper-picker")`)) {
        const n = await d.eval(page, `document.querySelector("video-helper-picker").dataset.count`);
        note(`chooser shown (${n} videos); taking the suggested one`);
        await shot(page, `${slug}-chooser`);
        await d.key(page, "Enter");
        await sleep(900);
      }
      const root = players[0]?.root ?? null, controls = players[0]?.controls ?? null;
      const s = await d.eval(page, `(() => {
        const t = document.querySelector('[data-video-helper-max="target"]');
        if (!t) return null;
        const r = t.getBoundingClientRect(), v = window.__liveVideo.getBoundingClientRect();
        const up = (el) => el.parentNode instanceof ShadowRoot ? el.parentNode.host : el.parentElement;
        const hidden = (el) => { for (let e = el; e; e = up(e)) if (e.getAttribute?.("data-video-helper-max") === "hidden") return true; return false; };
        const root = ${JSON.stringify(root)} && document.querySelector(${JSON.stringify(root)});
        const ctl = ${JSON.stringify(controls)} && document.querySelector(${JSON.stringify(controls)});
        return { fills: Math.abs(r.width - innerWidth) < 1 && Math.abs(r.height - innerHeight) < 1,
                 videoFills: Math.abs(v.width - innerWidth) <= 2 || Math.abs(v.height - innerHeight) <= 2,
                 tag: t.localName + (t.id ? "#" + t.id : "") + (typeof t.className === "string" && t.className ? "." + t.className.split(" ")[0] : ""),
                 holdsPlayer: !root || t === root || t.contains(root),
                 controlsKept: !ctl || !hidden(ctl) };
      })()`);
      if (check("maximize", s, s ? `target ${s.tag}` : "nothing was maximized")) {
        check("player fills the window", s.fills);
        check("video fills the window (one dimension, letterboxed)", s.videoFills);
        if (root) check(`whole ${players[0].name} player maximized`, s.holdsPlayer);
        if (controls) check(`${players[0].name} controls stay visible`, s.controlsKept);
      }
      await shot(page, `${slug}-maximized`);
      await d.key(page, "Escape");
      await sleep(600);
      check("Esc restores", (await d.eval(page, `document.querySelectorAll("[data-video-helper-max]").length`)) === 0);
      })()]);
    } catch (e) {
      check("no test errors", false, e.message);
      if (page) await shot(page, `${slug}-error`).catch(() => {});
    } finally {
      clearTimeout(timer);
      if (page) await d.closePage(page);
    }
  }
  return results;
}
