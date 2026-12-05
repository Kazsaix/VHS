// The end-to-end test suite, run identically against every browser driver.
import fs from "node:fs";
import path from "node:path";

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

/// Players tested one per page. Each fixture page registers window.fixture = { video, player, controls }.
export const players = [
  ["html5", "Plain HTML5 <video controls>"],
  ["videojs", "Video.js 8"],
  ["plyr", "Plyr 3"],
  ["mediaelement", "MediaElement.js 7"],
  ["clappr", "Clappr"],
  ["media-chrome", "media-chrome (web components)"],
  ["jwplayer", "JW Player 8 (structural replica)"],
  ["mse", "MSE streaming (hls.js/dash.js style)"],
  ["shadow", "Video inside an open shadow root"],
];

// Page-side helpers injected into evaluations.
const helpers = `
  const vw = innerWidth, vh = innerHeight;
  const box = (el) => { const r = el.getBoundingClientRect(); return { x: r.left, y: r.top, w: r.width, h: r.height, b: r.bottom }; };
  const up = (el) => el.parentNode instanceof ShadowRoot ? el.parentNode.host : el.parentElement;
  const closestComposed = (el, sel) => { for (let e = el; e; e = up(e)) if (e.matches?.(sel)) return e; return null; };
  const containsComposed = (outer, el) => { for (let e = el; e; e = up(e)) if (e === outer) return true; return false; };
  const marked = (root) => root.querySelectorAll("[data-video-helper-max]").length + root.querySelectorAll("style[data-video-helper-style]").length;
  const target = () => document.querySelector('[data-video-helper-max="target"]');
`;

export async function runSuite(d, { origin1, origin2, shotsDir }) {
  const results = [];
  let group = "";
  const check = (name, ok, detail = "") => {
    results.push({ group, name, ok: !!ok });
    console.log(`  ${ok ? "PASS" : "FAIL"}  ${name}${!ok && detail ? "  — " + detail : ""}`);
    return !!ok;
  };
  const skip = (name, why) => console.log(`  SKIP  ${name}  — ${why}`);
  const shot = async (page, name) => fs.writeFileSync(path.join(shotsDir, `${d.name}-${name}.png`), await d.screenshot(page));
  const evalH = (page, body) => d.eval(page, `(() => { ${helpers} ${body} })()`);
  const waitFor = async (page, expr, ms) => {
    for (const end = Date.now() + ms; Date.now() < end; await sleep(150)) if (await d.eval(page, expr).catch(() => false)) return true;
    return false;
  };
  const toggle = async (page) => { const r = await d.toggleMaximize(page); await sleep(700); return r; };

  // ---- Test clip -----------------------------------------------------------
  group = "setup";
  console.log("setup");
  const maker = await d.open(`${origin1}/fixtures/make-clip.html`);
  check("record a test clip (with a real duration) in the browser", await waitFor(maker, "window.clipUploaded === true", 20000),
    await d.eval(maker, "window.clipError ?? ''"));
  await d.closePage(maker);

  // ---- One player per page -------------------------------------------------
  for (const [id, label] of players) {
    group = id;
    console.log(label);
    const page = await d.open(`${origin1}/fixtures/${id}.html`);
    try {
      if (!check("player loads and plays", await waitFor(page, "window.fixtureReady === true", 20000))) {
        await shot(page, `${id}-not-ready`);
        continue;
      }
      await sleep(800); // content script attaches its overlay

      check("not mistaken for a live stream", await evalH(page, `
        return !fixture.video().parentNode.querySelector(":scope > video-helper-controller")?.hasAttribute("data-live");`));
      check("speed overlay attached to the video", await evalH(page, `
        const v = fixture.video(); return !!v.parentNode.querySelector(":scope > video-helper-controller");`));

      const rate = () => d.eval(page, "fixture.video().playbackRate");
      const r0 = await rate();
      await d.key(page, "d");
      const r1 = await rate();
      check("D speeds up by 0.1", Math.abs(r1 - (Math.round((r0 + 0.1) * 100) / 100)) < 1e-6, `${r0} -> ${r1}`);
      await d.key(page, "s");
      check("S slows down by 0.1", Math.abs((await rate()) - r0) < 1e-6, `-> ${await rate()}`);

      if (id === "html5") {
        // The rest of the default shortcuts, on the plain player.
        const near = async (want) => Math.abs((await rate()) - want) < 1e-6;
        await d.key(page, "d");
        await d.key(page, "r");
        check("R resets to 1.0×", await near(1), String(await rate()));
        await d.key(page, "r");
        check("R again returns to the previous speed", await near(1.1), String(await rate()));
        await d.key(page, "g");
        check("G jumps to the preferred 1.8×", await near(1.8), String(await rate()));
        await d.key(page, "g");
        check("G again returns to the previous speed", await near(1.1), String(await rate()));
        await d.eval(page, "fixture.video().currentTime = 2.5");
        await d.key(page, "z");
        check("Z rewinds 10 s", (await d.eval(page, "fixture.video().currentTime")) < 1);
        await d.eval(page, "txt.focus()");
        await d.key(page, "d");
        check("keys are ignored while typing in a text field", (await near(1.1)) && (await d.eval(page, "txt.value")) === "d",
          `rate ${await rate()}, input "${await d.eval(page, "txt.value")}"`);
        await d.eval(page, "txt.blur()");
        // Leave 1.1× as the last speed; the next group checks it is remembered.
      }

      const before = await evalH(page, "return box(fixture.player());");
      await toggle(page);
      const s = await evalH(page, `
        const t = target(), v = fixture.video(), c = fixture.controls(), p = fixture.player();
        if (!t) return { found: false };
        const tb = box(t), vb = box(v), cb = c && box(c);
        return {
          found: true, vw, vh, tb, vb, cb, tag: t.localName + (t.className ? "." + String(t.className).split(" ")[0] : ""),
          holdsPlayer: t === p || t.contains(p),
          controlsShown: !c || (!closestComposed(c, '[data-video-helper-max="hidden"]') && containsComposed(t, c)),
          overlayShown: !closestComposed(v.parentNode.querySelector(":scope > video-helper-controller"), '[data-video-helper-max="hidden"]'),
          headerHidden: getComputedStyle(document.querySelector("header")).visibility === "hidden",
        };`);
      if (!check("maximize finds the player", s.found)) { await shot(page, `${id}-not-maximized`); continue; }
      check("player fills the browser window", Math.abs(s.tb.w - s.vw) < 1 && Math.abs(s.tb.h - s.vh) < 1 && Math.abs(s.tb.x) < 1 && Math.abs(s.tb.y) < 1,
        `target ${s.tag} ${JSON.stringify(s.tb)} vs ${s.vw}x${s.vh}`);
      check("whole player maximized, not just the bare video", s.holdsPlayer, `target is ${s.tag}`);
      check("video fills the window", Math.abs(s.vb.w - s.vw) <= 2 && Math.abs(s.vb.h - s.vh) <= 2 && Math.abs(s.vb.x) <= 2 && Math.abs(s.vb.y) <= 2,
        `${JSON.stringify(s.vb)} vs ${s.vw}x${s.vh}`);
      check("player's own controls stay visible", s.controlsShown);
      if (s.cb) check("player's controls moved to the bottom of the window", s.cb.b <= s.vh + 1 && s.cb.b > s.vh * 0.85, JSON.stringify(s.cb));
      check("speed overlay stays visible", s.overlayShown);
      check("rest of the page hidden", s.headerHidden);
      await shot(page, `${id}-maximized`);

      await d.key(page, "Escape");
      await sleep(500);
      const after = await evalH(page, `return { left: marked(document) + marked(fixture.video().getRootNode()), b: box(fixture.player()) };`);
      check("Esc restores the page", after.left === 0, `${after.left} marks left`);
      check("player back to its original size", Math.abs(after.b.w - before.w) <= 2 && Math.abs(after.b.h - before.h) <= 2,
        `${JSON.stringify(before)} -> ${JSON.stringify(after.b)}`);

      if (id === "html5") {
        await d.key(page, "m", ["Alt", "Shift"]);
        await sleep(700);
        check("Alt+Shift+M (default shortcut, set in our settings) maximizes", await evalH(page, "return !!target();"));
        await d.key(page, "m", ["Alt", "Shift"]);
        await sleep(700);
        check("…and pressing it again restores", (await evalH(page, "return marked(document);")) === 0);
      }
    } catch (e) {
      check("no test errors", false, e.message);
    } finally {
      await d.closePage(page);
    }
  }

  // ---- Remembered speed ------------------------------------------------------
  group = "remembered";
  console.log("Remembered speed");
  {
    const page = await d.open(`${origin1}/fixtures/mse.html`);
    try {
      await waitFor(page, "window.fixtureReady === true", 20000);
      await sleep(800);
      const r = await d.eval(page, "fixture.video().playbackRate");
      check("a newly opened video starts at the last speed chosen (1.1×)", Math.abs(r - 1.1) < 1e-6, String(r));
      await d.key(page, "s");
      check("and it can be changed back (1.0×)", (await d.eval(page, "fixture.video().playbackRate")) === 1);
    } catch (e) {
      check("no test errors", false, e.message);
    } finally {
      await d.closePage(page);
    }
  }

  // ---- Live streams ---------------------------------------------------------
  group = "live";
  console.log("Live streams: speed control off by default");
  {
    // Make 1.1× the remembered speed, so we can see that live streams don't get it.
    const prep = await d.open(`${origin1}/fixtures/html5.html`);
    await waitFor(prep, "window.fixtureReady === true", 20000);
    await sleep(800);
    if ((await d.eval(prep, "fixture.video().playbackRate")) < 1.05) await d.key(prep, "d");
    await sleep(600);
    await d.closePage(prep);

    const liveCases = [
      ["live-infinity", "duration = Infinity (native HLS, dash.js, Shaka, Twitch)"],
      ["live-growing", "growing duration (hls.js default)"],
      ["jwplayer?live=1", "JW Player live flag"],
    ];
    const hostExpr = `fixture.video().parentNode.querySelector(":scope > video-helper-controller")`;
    for (const [fixturePath, label] of liveCases) {
      console.log("  " + label);
      const page = await d.open(`${origin1}/fixtures/${fixturePath.includes("?") ? fixturePath.replace("?", ".html?") : fixturePath + ".html"}`);
      try {
        await waitFor(page, "window.fixtureReady === true", 20000);
        const detected = await waitFor(page, `!!${hostExpr}?.hasAttribute("data-live")`, 15000);
        if (!check("detected as a live stream", detected)) { await shot(page, `live-${fixturePath.split("?")[0]}-not-detected`); continue; }
        await sleep(300);
        const rate = () => d.eval(page, "fixture.video().playbackRate");
        check("the remembered speed (1.1×) is not applied", (await rate()) === 1, String(await rate()));
        await d.eval(page, "keysSeen.length = 0");
        await d.key(page, "d");
        check("D leaves the speed alone", (await rate()) === 1, String(await rate()));
        check("…and the key goes on to the site", await d.eval(page, `keysSeen.includes("d")`));
        // A player nudging the speed to catch up with the live edge must not be undone
        // (for a normal paused video, the remembered speed would be restored).
        await d.eval(page, "fixture.video().pause(), fixture.video().playbackRate = 1.05");
        await sleep(400);
        check("the player's own speed changes are left alone", (await rate()) === 1.05, String(await rate()));
        await d.eval(page, "fixture.video().play()");
        if (fixturePath === "live-infinity") {
          const vb = await evalH(page, "return box(fixture.video());");
          await d.click(page, vb.x + 30, vb.y + 22);
          check("clicking the speed (showing LIVE) doesn't change the speed", (await rate()) === 1.05, String(await rate()));
        }
        await shot(page, `live-${fixturePath.split("?")[0]}`);

        if (fixturePath === "live-infinity") {
          if (d.extensionEval) {
            const setLive = (on) => d.extensionEval(`chrome.storage.local.get("settings").then((o) => chrome.storage.local.set({ settings: { ...(o.settings ?? {}), liveSpeedControl: ${on} } }))`);
            await setLive(true);
            await sleep(500);
            const before = await rate();
            await d.key(page, "d");
            check("with \"allow speed control on live streams\" on, D works on a live stream",
              Math.abs((await rate()) - (Math.round((before + 0.1) * 100) / 100)) < 1e-6, `${before} -> ${await rate()}`);
            await setLive(false);
          } else {
            skip("\"allow speed control on live streams\" setting", "this browser's automation can't change extension storage");
          }
        }
      } catch (e) {
        check("no test errors", false, e.message);
      } finally {
        await d.closePage(page);
      }
    }
  }

  // ---- Cross-origin embed --------------------------------------------------
  group = "iframe";
  console.log("Cross-origin iframe embed (YouTube/Vimeo style)");
  {
    const page = await d.open(`${origin1}/fixtures/iframe.html?embed=${encodeURIComponent(origin2)}`);
    try {
      check("embed loads", await waitFor(page, "window.fixtureReady === true", 20000));
      await waitFor(page, "typeof window.embedRate === 'number'", 5000);
      await sleep(500);
      const before = await d.eval(page, "window.embedRate");
      await d.key(page, "d");
      await sleep(400);
      const after = await d.eval(page, "window.embedRate");
      check("D pressed in the outer page speeds up the video in the iframe", Math.abs(after - (Math.round((before + 0.1) * 100) / 100)) < 1e-6,
        `${before} -> ${after}`);
      await d.key(page, "s");
      await toggle(page);
      const s = await evalH(page, `const f = fixture.player(); return { role: f.dataset.videoHelperMax, b: box(f), vw, vh };`);
      check("iframe fills the window", s.role === "target" && Math.abs(s.b.w - s.vw) < 1 && Math.abs(s.b.h - s.vh) < 1, JSON.stringify(s));
      await shot(page, "iframe-maximized");
      await d.key(page, "Escape");
      await sleep(500);
      check("Esc restores", (await evalH(page, "return marked(document);")) === 0);
    } catch (e) {
      check("no test errors", false, e.message);
    } finally {
      await d.closePage(page);
    }
  }

  // ---- Several videos: choosing which one ------------------------------------
  group = "multi";
  console.log("Several videos on one page: choosing which to maximize");
  {
    const page = await d.open(`${origin1}/fixtures/multi.html?embed=${encodeURIComponent(origin2)}`);
    const maxState = () => evalH(page, `
      const t = target();
      return { a: !!t && t.contains(a), b: !!t && t.contains(b), c: !!t && t === c, d: !!t && t.contains(d),
               picker: !!document.querySelector("video-helper-picker"), marks: marked(document) };`);
    const restoreAll = async () => { await d.key(page, "Escape"); await sleep(500); };
    const rectOf = (id) => evalH(page, `return box(document.getElementById("${id}"));`);
    try {
      check("page with 4 videos loads", await waitFor(page, "window.fixtureReady === true", 25000));
      await sleep(800);

      await toggle(page);
      const picker = await evalH(page, `const h = document.querySelector("video-helper-picker");
        return { count: h?.dataset.count, boxes: h?.dataset.boxes, marks: marked(document) };`);
      check("maximize shows a chooser instead of guessing", picker.count !== undefined && picker.marks === 0, JSON.stringify(picker));
      check("chooser offers A, B and the iframe video; skips the tiny preview", picker.count === "3" && picker.boxes === "2", JSON.stringify(picker));
      await shot(page, "multi-chooser");

      await d.key(page, "2");
      let st = await maxState();
      check("pressing 2 maximizes video B", st.b && !st.a && !st.picker, JSON.stringify(st));
      await shot(page, "multi-chose-B");

      await toggle(page);
      check("maximize shortcut again restores", (await maxState()).marks === 0);

      await toggle(page);
      await d.key(page, "3");
      st = await maxState();
      check("pressing 3 maximizes the video in the cross-origin iframe", st.c && !st.picker, JSON.stringify(st));
      await restoreAll();
      check("Esc restores", (await maxState()).marks === 0);

      await toggle(page);
      await d.key(page, "Escape");
      st = await maxState();
      check("Esc cancels the chooser without maximizing", !st.picker && st.marks === 0, JSON.stringify(st));

      await toggle(page);
      const rb = await rectOf("b");
      await d.click(page, rb.x + rb.w / 2, rb.y + rb.h / 2);
      await sleep(600);
      st = await maxState();
      check("clicking video B in the chooser maximizes it", st.b && !st.a, JSON.stringify(st));
      await restoreAll();

      await toggle(page);
      await d.key(page, "Enter");
      await sleep(300);
      st = await maxState();
      check("Enter takes the suggested video (A, the largest)", st.a && !st.b, JSON.stringify(st));
      await restoreAll();

      // The ⤢ button is the first button on the speed overlay (shown on hover).
      const clickMaximizeButton = async (x, y) => { await d.move(page, x + 30, y + 22); await d.click(page, x + 75, y + 22); await sleep(700); };
      const rb2 = await rectOf("b");
      await clickMaximizeButton(rb2.x, rb2.y);
      st = await maxState();
      check("⤢ on video B's controller maximizes B directly", st.b && !st.a && !st.picker, JSON.stringify(st));
      await shot(page, "multi-button-B");
      const vb = await evalH(page, `return box(b);`);
      await clickMaximizeButton(vb.x, vb.y);
      check("⤢ again restores", (await maxState()).marks === 0);

      await d.clickInFrame(page, "#c", 75, 22, { x: 30, y: 22 });
      await sleep(700);
      st = await maxState();
      check("⤢ on the iframe video's controller maximizes the iframe", st.c, JSON.stringify(st));
      await restoreAll();
      check("Esc in the page restores the iframe", (await maxState()).marks === 0);

      if (d.extensionEval) {
        await d.extensionEval(`chrome.storage.local.get("settings").then((o) => chrome.storage.local.set({ settings: { ...(o.settings ?? {}), askWhichVideo: false } }))`);
        await toggle(page);
        st = await maxState();
        check("with \"let me choose\" off, the largest video is maximized directly", st.a && !st.picker, JSON.stringify(st));
        await restoreAll();
        await d.extensionEval(`chrome.storage.local.get("settings").then((o) => chrome.storage.local.set({ settings: { ...(o.settings ?? {}), askWhichVideo: true } }))`);
      } else {
        skip("\"let me choose\" setting off", "this browser's automation can't change extension storage");
      }
    } catch (e) {
      check("no test errors", false, e.message);
    } finally {
      await d.closePage(page);
    }
  }

  // ---- Ads -------------------------------------------------------------------
  for (const [id, label] of [["youtube-ad", "YouTube ad (replica of its player markers)"], ["twitch-ad", "Twitch ad (replica of its player markers)"]]) {
    group = id;
    console.log(label);
    const page = await d.open(`${origin1}/fixtures/${id}.html`);
    try {
      check("player loads and plays", await waitFor(page, "window.fixtureReady === true", 20000));
      await sleep(800);
      const muted = () => d.eval(page, "fixture.video().muted");
      const badge = () => evalH(page, `return fixture.video().parentNode.querySelector(":scope > video-helper-controller")?.getAttribute("data-badge") ?? null;`);
      await d.eval(page, "fixture.video().muted = false");
      await d.eval(page, "ad(true)");
      await sleep(900);
      check("muted when an ad starts", await muted());
      check("controller shows \"AD · muted\"", (await badge()) === "AD · muted", String(await badge()));
      await shot(page, `${id}-muted`);
      await d.eval(page, "fixture.video().muted = false"); // the player re-applies its volume mid-ad
      await sleep(900);
      check("stays muted if the player unmutes during the ad", await muted());
      await d.eval(page, "ad(false)");
      await sleep(900);
      check("sound comes back when the ad ends", !(await muted()));
      check("controller back to the speed", (await badge()) === null, String(await badge()));
      await d.eval(page, "(fixture.video().muted = true, ad(true))");
      await sleep(900);
      await d.eval(page, "ad(false)");
      await sleep(900);
      check("a video you muted yourself stays muted after the ad", await muted());

      if (id === "youtube-ad") {
        if (d.extensionEval) {
          const setMute = (on) => d.extensionEval(`chrome.storage.local.get("settings").then((o) => chrome.storage.local.set({ settings: { ...(o.settings ?? {}), muteAds: ${on} } }))`);
          await setMute(false);
          await sleep(400);
          await d.eval(page, "(fixture.video().muted = false, ad(true))");
          await sleep(900);
          check("with \"Mute ads\" off, ads aren't muted", !(await muted()));
          await d.eval(page, "ad(false)");
          await setMute(true);
        } else {
          skip("\"Mute ads\" setting off", "this browser's automation can't change extension storage");
        }
      }
    } catch (e) {
      check("no test errors", false, e.message);
    } finally {
      await d.closePage(page);
    }
  }

  // ---- Speed changes made by the site ---------------------------------------------------
  group = "site-speed";
  console.log("Speed changes made by the site (YouTube replica: one <video> reused for every video and ad)");
  {
    const page = await d.open(`${origin1}/fixtures/youtube-ad.html`);
    try {
      await waitFor(page, "window.fixtureReady === true", 20000);
      await sleep(2000);
      const rate = () => d.eval(page, "fixture.video().playbackRate");
      await d.key(page, "d");
      const remembered = await rate();
      const newSource = async (src) => {
        await d.eval(page, `(() => { const v = fixture.video(); window.started = false;
          v.addEventListener("playing", () => (window.started = true), { once: true }); v.src = "${src}"; v.play().catch(() => {}); })()`);
        return waitFor(page, "window.started === true", 10000);
      };

      await d.eval(page, "ad(true)");
      await sleep(900);
      await d.eval(page, "fixture.video().playbackRate = 1"); // the player forces 1× for the ad
      await sleep(300);
      check("during an ad, the player's 1× is left alone", (await rate()) === 1, String(await rate()));
      await d.eval(page, "ad(false)");
      await sleep(900);
      check(`after the ad, the remembered speed (${remembered}×) comes back`, (await rate()) === remembered, String(await rate()));

      await d.eval(page, "fixture.video().playbackRate = 1.3"); // e.g. the site's own speed menu
      await sleep(300);
      check("a speed change by the site while playing is kept for that video", (await rate()) === 1.3, String(await rate()));
      check("next video in the same <video> element starts at the remembered speed again", await newSource("/clip.webm?next") && (await rate()) === remembered,
        String(await rate()));

      await newSource("/clip.webm?third");
      await d.eval(page, "fixture.video().playbackRate = 1"); // the site resetting the speed as the video starts
      await sleep(300);
      check("the site resetting the speed just as a video starts is undone", (await rate()) === remembered, String(await rate()));

      const other = await d.open(`${origin1}/fixtures/html5.html`);
      await waitFor(other, "window.fixtureReady === true", 20000);
      await sleep(800);
      const r2 = await d.eval(other, "fixture.video().playbackRate");
      check("the site's changes didn't replace the remembered speed (new tab)", r2 === remembered, `${r2} vs ${remembered}`);
      await d.closePage(other);
    } catch (e) {
      check("no test errors", false, e.message);
    } finally {
      await d.closePage(page);
    }
  }

  // ---- Overlay: click to cycle speeds, drag to move ---------------------------------
  group = "overlay";
  console.log("Speed overlay: click to cycle, drag to move");
  {
    const page = await d.open(`${origin1}/fixtures/html5.html`);
    try {
      await waitFor(page, "window.fixtureReady === true", 20000);
      await sleep(800);
      const rate = () => d.eval(page, "fixture.video().playbackRate");
      const vb = await evalH(page, "return box(fixture.video());");
      // The overlay is in a closed shadow root, so find it by hit-testing: the box (relative to
      // the video) covered by points that land on our controller.
      const panelBox = () => evalH(page, `
        const v = box(fixture.video()); let x0 = 1e9, y0 = 1e9, x1 = -1e9, y1 = -1e9;
        for (let y = v.y - 40; y < v.b + 40; y += 3) for (let x = v.x - 40; x < v.x + v.w + 40; x += 3)
          if (document.elementFromPoint(x, y)?.localName === "video-helper-controller")
            x0 = Math.min(x0, x), y0 = Math.min(y0, y), x1 = Math.max(x1, x), y1 = Math.max(y1, y);
        return x1 < 0 ? null : { x: x0 - v.x, y: y0 - v.y, r: x1 - v.x, b: y1 - v.y, vw: v.w, vh: v.h };`);
      const near = (a, b, tol = 5) => Math.abs(a - b) <= tol;
      const hasHost = () => evalH(page, `return !!fixture.video().parentNode.querySelector(":scope > video-helper-controller");`);

      await d.eval(page, `fixture.video().parentNode.querySelector(":scope > video-helper-controller").remove()`);
      await sleep(400);
      check("if the page removes the controller, it comes back", await hasHost());
      await d.eval(page, `(() => { const box = document.createElement("div"); box.id = "moved"; document.querySelector("main").prepend(box); box.append(fixture.video()); })()`);
      await sleep(400);
      check("if the page moves the video elsewhere, the controller moves with it",
        (await hasHost()) && (await evalH(page, `return fixture.video().parentNode.id === "moved" && document.querySelectorAll("video-helper-controller").length === 1;`)));
      await d.eval(page, `(() => { const v = fixture.video(); document.querySelector("main").insertBefore(v, document.querySelector("main p")); document.getElementById("moved").remove(); v.play(); })()`);
      await sleep(1600); // past the moment after a video starts in which the site's speed changes are undone

      await d.eval(page, "fixture.video().playbackRate = 1");
      await sleep(300);
      const seen = [];
      for (let i = 0; i < 4; i++) { await d.click(page, vb.x + 30, vb.y + 22); seen.push(await rate()); }
      check("clicking the speed cycles 1 → 2 → 3 → 0.5 → 1 (default list)", seen.join() === "2,3,0.5,1", seen.join());
      await d.eval(page, "fixture.video().playbackRate = 1.3");
      await sleep(300);
      await d.click(page, vb.x + 30, vb.y + 22);
      check("from a speed not in the list, it goes to the next listed speed up (1.3 → 2)", (await rate()) === 2, String(await rate()));

      let pb = await panelBox();
      check("controller starts at the video's top-left corner", pb && near(pb.x, 10) && near(pb.y, 10), JSON.stringify(pb));
      await d.drag(page, vb.x + 30, vb.y + 22, vb.x + 330, vb.y + 222);
      await sleep(200);
      pb = await panelBox();
      check("dragging the speed moves the controller", pb && near(pb.x, 310) && near(pb.y, 210), JSON.stringify(pb));
      check("…without changing the speed", (await rate()) === 2, String(await rate()));
      await shot(page, "overlay-dragged");

      await d.drag(page, vb.x + 330, vb.y + 222, vb.x + vb.w + 200, vb.y + vb.h + 200);
      await sleep(200);
      pb = await panelBox();
      check("it can't be dragged out of the video", pb && pb.r <= pb.vw && pb.b <= pb.vh && pb.b >= pb.vh - 8, JSON.stringify(pb));

      await d.eval(page, `Object.assign(fixture.video().style, { width: "960px", height: "540px" })`);
      await sleep(500);
      pb = await panelBox();
      check("when the video is resized, it keeps its place relative to the video",
        pb && pb.vw === 960 && pb.b <= pb.vh && pb.b > pb.vh * 0.85 && pb.x > pb.vw * 0.5, JSON.stringify(pb));

      // The ⠿ grip is at the right end of the controller while it's hovered.
      await d.move(page, vb.x + pb.x + 15, vb.y + pb.y + 10);
      const hovered = await panelBox();
      await d.doubleClick(page, vb.x + hovered.r - 12, vb.y + (hovered.y + hovered.b) / 2);
      await sleep(200);
      pb = await panelBox();
      check("double-clicking ⠿ puts it back in the corner", pb && near(pb.x, 10) && near(pb.y, 10), JSON.stringify({ hovered, pb }));
      check("…and doesn't change the speed", (await rate()) === 2, String(await rate()));

      if (d.extensionEval) {
        const setCycle = (list) => d.extensionEval(`chrome.storage.local.get("settings").then((o) => chrome.storage.local.set({ settings: { ...(o.settings ?? {}), cycleSpeeds: ${JSON.stringify(list)} } }))`);
        await setCycle([1.5, 0.75]);
        await sleep(400);
        await d.eval(page, "fixture.video().playbackRate = 1");
        await sleep(300);
        const custom = [];
        for (let i = 0; i < 3; i++) { await d.click(page, vb.x + 30, vb.y + 22); custom.push(await rate()); }
        check("a custom list (1.5, 0.75) is used, in its own order", custom.join() === "1.5,0.75,1.5", custom.join());
        await setCycle([]);
        await sleep(400);
        await d.click(page, vb.x + 30, vb.y + 22);
        check("with an empty list, clicking the speed does nothing", (await rate()) === 1.5, String(await rate()));
        await d.extensionEval(`chrome.storage.local.get("settings").then(({ settings: { cycleSpeeds, ...rest } = {} }) => chrome.storage.local.set({ settings: rest }))`);
      } else {
        skip("custom / empty cycle list", "this browser's automation can't change extension storage");
      }
    } catch (e) {
      check("no test errors", false, e.message);
    } finally {
      await d.closePage(page);
    }
  }

  // ---- Shortcut settings --------------------------------------------------------
  group = "shortcuts";
  console.log("Shortcuts are all in our settings");
  if (d.extensionEval) {
    const page = await d.open(`${origin1}/fixtures/html5.html`);
    try {
      await waitFor(page, "window.fixtureReady === true", 20000);
      await sleep(800);
      const maximized = () => evalH(page, "return !!target();");
      const store = (settings) => d.extensionEval(`chrome.storage.local.set({ settings: ${JSON.stringify(settings)} })`);

      // Settings saved by an older version: no maximize shortcut in the list (it used to be a browser command).
      await store({ bindings: [{ action: "slower", key: "s", value: 0.1 }, { action: "faster", key: "d", value: 0.1 }] });
      await sleep(500);
      await d.key(page, "m", ["Alt", "Shift"]);
      await sleep(700);
      check("older saved settings get the Alt+Shift+M maximize shortcut added", await maximized());
      await d.key(page, "Escape");
      await sleep(500);

      // Rebinding maximize in our settings takes effect (no browser shortcut page involved).
      await store({ version: 2, bindings: [{ action: "maximize", key: "k", value: 0, ctrl: true, alt: true }, { action: "faster", key: "d", value: 0.1 }] });
      await sleep(500);
      await d.key(page, "m", ["Alt", "Shift"]);
      await sleep(700);
      check("after rebinding, the old Alt+Shift+M does nothing", !(await maximized()));
      await d.key(page, "k", ["Ctrl", "Alt"]);
      await sleep(700);
      check("…and the new Ctrl+Alt+K maximizes", await maximized());
      await d.key(page, "Escape");
      await sleep(500);

      // The settings page shows the maximize shortcut and records key combinations.
      await d.extensionEval(`chrome.storage.local.remove("settings")`);
      await d.extensionEval("location.reload()").catch(() => {});
      await sleep(1500);
      const rowsShown = await d.extensionEval(`[...document.querySelectorAll("#bindings tbody tr")]
        .map((tr) => tr.querySelector("select").value + "=" + tr.querySelector("input.key").value).join(", ")`);
      check("settings page lists maximize with Alt+Shift+M alongside the speed keys",
        rowsShown.includes("maximize=Alt+Shift+M") && rowsShown.includes("faster=D"), rowsShown);
      const cycleField = await d.extensionEval(`document.getElementById("cycleSpeeds").value`);
      check("settings page shows the default cycle speeds 0.5, 1, 2, 3", cycleField === "0.5, 1, 2, 3", cycleField);
      const recorded = await d.extensionEval(`(() => {
        const tr = [...document.querySelectorAll("#bindings tbody tr")].find((r) => r.querySelector("select").value === "maximize");
        const box = tr.querySelector("input.key");
        box.dispatchEvent(new KeyboardEvent("keydown", { key: "k", code: "KeyK", ctrlKey: true, altKey: true, bubbles: true }));
        document.getElementById("save").click();
        return box.value; })()`);
      await sleep(600);
      const saved = await d.extensionEval(`chrome.storage.local.get("settings").then((o) => o.settings.bindings.find((b) => b.action === "maximize"))`);
      check("pressing Ctrl+Alt+K in the key box records and saves it",
        recorded === "Ctrl+Alt+K" && saved?.key === "k" && saved.ctrl && saved.alt && !saved.shift, JSON.stringify({ recorded, saved }));
    } catch (e) {
      check("no test errors", false, e.message);
    } finally {
      await d.extensionEval(`chrome.storage.local.remove("settings")`); // back to defaults
      await sleep(400);
      await d.closePage(page);
    }
  } else {
    skip("rebinding shortcuts / settings migration", "this browser's automation can't change extension storage");
  }

  group = "extension";
  console.log("Extension");
  check("no errors from the extension's own code", d.errors.length === 0, d.errors.join(" | "));
  return results;
}
