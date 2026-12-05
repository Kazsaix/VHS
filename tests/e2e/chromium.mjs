// Driver for Chromium browsers (Edge, Chromium, Chrome for Testing) over the DevTools protocol.
// Branded Google Chrome ignores --load-extension, so it can't be used here.
import { spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const keyInfo = (k) => {
  if (k === "Escape") return { key: k, code: "Escape", windowsVirtualKeyCode: 27 };
  if (k === "Enter") return { key: k, code: "Enter", windowsVirtualKeyCode: 13, text: "\r" };
  if (/^[0-9]$/.test(k)) return { key: k, code: "Digit" + k, windowsVirtualKeyCode: 48 + +k, text: k };
  return { key: k, code: "Key" + k.toUpperCase(), windowsVirtualKeyCode: k.toUpperCase().charCodeAt(0), text: k };
};

export async function launch({ exe, extDir, tmp, offline = true }) {
  // Port 0: the browser picks a free port (Windows reserves many ranges) and writes it to
  // <profile>/DevToolsActivePort.
  const profile = path.join(tmp, "profile");
  const proc = spawn(exe, [
    "--headless=new", "--remote-debugging-port=0", `--user-data-dir=${profile}`,
    `--load-extension=${extDir}`, `--disable-extensions-except=${extDir}`, "--no-first-run",
    "--no-default-browser-check", "--autoplay-policy=no-user-gesture-required", "--window-size=1100,900",
    // Offline suite: every host except the local test servers fails to resolve.
    ...(offline ? ["--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1, EXCLUDE localhost"] : []),
    "about:blank",
  ], { stdio: "ignore" });

  let ws, nextId = 1;
  const pending = new Map();
  const errors = [];
  for (let i = 0; i < 75 && !ws; i++) {
    try {
      const [port, wsPath] = fs.readFileSync(path.join(profile, "DevToolsActivePort"), "utf8").split("\n");
      ws = new WebSocket(`ws://127.0.0.1:${port.trim()}${wsPath.trim()}`);
    } catch { await sleep(200); }
  }
  if (!ws) throw new Error("browser did not start");
  await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
  ws.onmessage = (m) => {
    const msg = JSON.parse(m.data);
    if (msg.id && pending.has(msg.id)) {
      const p = pending.get(msg.id); pending.delete(msg.id);
      msg.error ? p.reject(new Error(JSON.stringify(msg.error))) : p.resolve(msg.result);
    } else if (msg.method === "Runtime.exceptionThrown") {
      const d = msg.params.exceptionDetails;
      const text = (d.exception?.description ?? d.text) + " " + (d.url ?? "");
      if (/-extension:\/\/|VideoHelpers/.test(text)) errors.push(text);
    } else if (msg.method === "Runtime.consoleAPICalled" && ["error", "warning"].includes(msg.params.type)) {
      const text = msg.params.args.map((a) => a.value ?? a.description).join(" ");
      const where = msg.params.stackTrace?.callFrames?.map((f) => f.url).join(" ") ?? "";
      if (/-extension:\/\//.test(where) || /VideoHelpers/.test(text)) errors.push(text);
    }
  };
  const send = (method, params = {}, sessionId) => new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params, sessionId }));
  });
  const attach = async (targetId) => {
    const { sessionId } = await send("Target.attachToTarget", { targetId, flatten: true });
    await send("Runtime.enable", {}, sessionId);
    return { targetId, sessionId };
  };
  const evaluate = async (page, expression) => {
    const r = await send("Runtime.evaluate", { expression: `(async () => (${expression}))()`, awaitPromise: true, returnByValue: true }, page.sessionId);
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description ?? r.exceptionDetails.text);
    return r.result.value;
  };

  // Find our service worker (the browser has built-in extensions too).
  let sw;
  for (let i = 0; i < 60 && !sw; i++) {
    for (const t of (await send("Target.getTargets")).targetInfos.filter((t) => t.type === "service_worker")) {
      const s = await attach(t.targetId).catch(() => null);
      if (s && (await evaluate(s, "chrome.runtime.getManifest?.().name").catch(() => null)) === "VideoHelpers") { sw = s; break; }
      if (s) await send("Target.detachFromTarget", { sessionId: s.sessionId }).catch(() => {});
    }
    if (!sw) await sleep(250);
  }
  if (!sw) throw new Error("extension service worker not found");

  // An extension page to send messages from (opening it via CDP directly is blocked).
  await evaluate(sw, "chrome.tabs.create({ url: chrome.runtime.getURL('options.html'), active: false }).then(() => 1)");
  let ext;
  for (let i = 0; i < 40 && !ext; i++) {
    const t = (await send("Target.getTargets")).targetInfos.find((t) => t.url.endsWith("/options.html"));
    if (t) ext = await attach(t.targetId); else await sleep(150);
  }

  const activate = async (page) => { await send("Target.activateTarget", { targetId: page.targetId }); await sleep(100); };

  return {
    name: "chromium",
    errors,
    async open(url) {
      const { targetId } = await send("Target.createTarget", { url });
      const page = await attach(targetId);
      await send("Page.enable", {}, page.sessionId);
      await activate(page);
      return page;
    },
    eval: evaluate,
    /// Press a key, optionally with modifiers: key(page, "m", ["Alt", "Shift"]).
    async key(page, k, mods = []) {
      await activate(page);
      const bits = { Alt: 1, Ctrl: 2, Meta: 4, Shift: 8 };
      const modifiers = mods.reduce((n, m) => n | bits[m], 0);
      const info = keyInfo(k);
      if (mods.includes("Shift") && k.length === 1) info.key = k.toUpperCase();
      if (mods.some((m) => m !== "Shift")) delete info.text; // Ctrl/Alt/Meta combos type nothing
      await send("Input.dispatchKeyEvent", { type: "keyDown", modifiers, ...info }, page.sessionId);
      await send("Input.dispatchKeyEvent", { type: "keyUp", modifiers, ...info, text: undefined }, page.sessionId);
      await sleep(150);
    },
    async move(page, x, y) {
      await send("Input.dispatchMouseEvent", { type: "mouseMoved", x, y }, page.sessionId);
      await sleep(150);
    },
    async click(page, x, y) {
      await activate(page);
      await send("Input.dispatchMouseEvent", { type: "mouseMoved", x, y }, page.sessionId);
      await send("Input.dispatchMouseEvent", { type: "mousePressed", x, y, button: "left", clickCount: 1 }, page.sessionId);
      await send("Input.dispatchMouseEvent", { type: "mouseReleased", x, y, button: "left", clickCount: 1 }, page.sessionId);
      await sleep(150);
    },
    async doubleClick(page, x, y) {
      await activate(page);
      await send("Input.dispatchMouseEvent", { type: "mouseMoved", x, y }, page.sessionId);
      for (const clickCount of [1, 2]) {
        await send("Input.dispatchMouseEvent", { type: "mousePressed", x, y, button: "left", clickCount }, page.sessionId);
        await send("Input.dispatchMouseEvent", { type: "mouseReleased", x, y, button: "left", clickCount }, page.sessionId);
      }
      await sleep(150);
    },
    /// Press at (x1, y1), move to (x2, y2) in steps, release.
    async drag(page, x1, y1, x2, y2) {
      await activate(page);
      await send("Input.dispatchMouseEvent", { type: "mouseMoved", x: x1, y: y1 }, page.sessionId);
      await send("Input.dispatchMouseEvent", { type: "mousePressed", x: x1, y: y1, button: "left", clickCount: 1 }, page.sessionId);
      for (let i = 1; i <= 10; i++) {
        const x = x1 + ((x2 - x1) * i) / 10, y = y1 + ((y2 - y1) * i) / 10;
        await send("Input.dispatchMouseEvent", { type: "mouseMoved", x, y, button: "left", buttons: 1 }, page.sessionId);
        await sleep(16);
      }
      await send("Input.dispatchMouseEvent", { type: "mouseReleased", x: x2, y: y2, button: "left", clickCount: 1 }, page.sessionId);
      await sleep(150);
    },
    /// Hover then click at (x, y) inside the iframe matching `selector` (CDP routes page
    /// coordinates into out-of-process frames itself).
    async clickInFrame(page, selector, x, y, hover) {
      const r = await evaluate(page, `(() => { const r = document.querySelector(${JSON.stringify(selector)}).getBoundingClientRect(); return { x: r.left, y: r.top }; })()`);
      if (hover) await this.move(page, r.x + hover.x, r.y + hover.y);
      await this.click(page, r.x + x, r.y + y);
    },
    async screenshot(page) {
      return Buffer.from((await send("Page.captureScreenshot", { format: "png" }, page.sessionId)).data, "base64");
    },
    /// Same message the toolbar popup sends; returns the background's result string.
    async toggleMaximize(page) {
      await activate(page);
      return evaluate(ext, `chrome.tabs.query({ active: true, lastFocusedWindow: true })
        .then(([t]) => chrome.runtime.sendMessage({ kind: "toggle-maximize", tabId: t.id })).then((r) => r.result)`);
    },
    /// Run code in an extension page (storage access etc.).
    extensionEval: (expr) => evaluate(ext, expr),
    async closePage(page) { await send("Target.closeTarget", { targetId: page.targetId }).catch(() => {}); },
    async close() {
      try { await send("Browser.close"); } catch {}
      ws.close();
      await sleep(500);
      proc.kill();
    },
  };
}
