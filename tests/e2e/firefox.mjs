// Driver for Firefox over WebDriver BiDi. The extension is temporarily installed into a
// throwaway profile.
import { spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const keyValue = (k) => ({ Escape: "", Enter: "" })[k] ?? k;

export async function launch({ exe, extDir, tmp, offline = true }) {
  const profile = path.join(tmp, "profile");
  fs.mkdirSync(profile, { recursive: true });
  fs.writeFileSync(path.join(profile, "user.js"), [
    `user_pref("media.autoplay.default", 0);`,
    `user_pref("browser.shell.checkDefaultBrowser", false);`,
    `user_pref("datareporting.policy.dataSubmissionEnabled", false);`,
    `user_pref("toolkit.telemetry.enabled", false);`,
    `user_pref("app.update.enabled", false);`,
    // Offline suite: route everything but the local servers to a dead proxy.
    ...(offline ? [
    `user_pref("network.proxy.type", 1);`,
    `user_pref("network.proxy.http", "127.0.0.1");`, `user_pref("network.proxy.http_port", 9);`,
    `user_pref("network.proxy.ssl", "127.0.0.1");`, `user_pref("network.proxy.ssl_port", 9);`,
    `user_pref("network.proxy.no_proxies_on", "localhost, 127.0.0.1");`,
    `user_pref("network.proxy.allow_hijacking_localhost", false);`,
    ] : []),
  ].join("\n"));
  const proc = spawn(exe, ["--headless", "--no-remote", "--profile", profile, "--remote-debugging-port", "0",
    "--width", "1100", "--height", "900"],
    { stdio: "ignore" });

  let ws, nextId = 1;
  const pending = new Map();
  const errors = [];
  // Port 0: Firefox picks a free port and writes it to <profile>/WebDriverBiDiServer.json.
  for (let i = 0; i < 100 && !ws; i++) {
    try {
      const info = JSON.parse(fs.readFileSync(path.join(profile, "WebDriverBiDiServer.json"), "utf8"));
      const w = new WebSocket(`ws://${info.ws_host}:${info.ws_port}/session`);
      await new Promise((ok, no) => { w.onopen = ok; w.onerror = no; });
      ws = w;
    } catch { await sleep(300); }
  }
  if (!ws) throw new Error("browser did not start");
  ws.onmessage = (m) => {
    const msg = JSON.parse(m.data);
    if (msg.id && pending.has(msg.id)) {
      const p = pending.get(msg.id); pending.delete(msg.id);
      msg.type === "error" ? p.reject(new Error(msg.error + ": " + msg.message)) : p.resolve(msg.result);
    } else if (msg.method === "log.entryAdded" && ["error", "warn"].includes(msg.params.level)) {
      const where = msg.params.stackTrace?.callFrames?.map((f) => f.url).join(" ") ?? "";
      if (/-extension:\/\//.test(where) || /VideoHelpers/.test(msg.params.text)) errors.push(msg.params.text);
    }
  };
  const send = (method, params = {}) => new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params }));
  });

  const session = await send("session.new", { capabilities: {} });
  await send("session.subscribe", { events: ["log.entryAdded"] });
  await send("webExtension.install", { extensionData: { type: "path", path: extDir } });

  const evaluate = async (context, expression) => {
    const r = await send("script.evaluate", {
      expression: `(async () => JSON.stringify(await (${expression})))()`, target: { context }, awaitPromise: true,
    });
    if (r.type !== "success") throw new Error(r.exceptionDetails?.text ?? JSON.stringify(r));
    return r.result.value === undefined ? undefined : JSON.parse(r.result.value);
  };
  const activate = async (context) => { await send("browsingContext.activate", { context }); await sleep(100); };
  const pointer = (context, actions) => send("input.performActions", {
    context, actions: [{ type: "pointer", id: "mouse", parameters: { pointerType: "mouse" }, actions }],
  });

  return {
    name: "firefox",
    version: session.capabilities.browserVersion,
    errors,
    async open(url) {
      const { context } = await send("browsingContext.create", { type: "tab" });
      await send("browsingContext.navigate", { context, url, wait: "complete" });
      return context;
    },
    eval: evaluate,
    /// Press a key, optionally with modifiers: key(context, "m", ["Alt", "Shift"]).
    async key(context, k, mods = []) {
      await activate(context);
      const modKeys = { Alt: "\uE00A", Shift: "\uE008", Ctrl: "\uE009", Meta: "\uE03D" };
      const value = mods.includes("Shift") && k.length === 1 ? k.toUpperCase() : keyValue(k);
      const down = mods.map((m) => ({ type: "keyDown", value: modKeys[m] }));
      const up = mods.map((m) => ({ type: "keyUp", value: modKeys[m] })).reverse();
      await send("input.performActions", { context, actions: [{ type: "key", id: "kb",
        actions: [...down, { type: "keyDown", value }, { type: "keyUp", value }, ...up] }] });
      await send("input.releaseActions", { context });
      await sleep(150);
    },
    async move(context, x, y) {
      await pointer(context, [{ type: "pointerMove", x: Math.round(x), y: Math.round(y), origin: "viewport" }]);
      await sleep(150);
    },
    async click(context, x, y) {
      await activate(context);
      await pointer(context, [
        { type: "pointerMove", x: Math.round(x), y: Math.round(y), origin: "viewport" },
        { type: "pointerDown", button: 0 }, { type: "pointerUp", button: 0 },
      ]);
      await sleep(150);
    },
    async doubleClick(context, x, y) {
      await activate(context);
      const at = { type: "pointerMove", x: Math.round(x), y: Math.round(y), origin: "viewport" };
      await pointer(context, [at, { type: "pointerDown", button: 0 }, { type: "pointerUp", button: 0 },
        { type: "pointerDown", button: 0 }, { type: "pointerUp", button: 0 }]);
      await sleep(150);
    },
    /// Press at (x1, y1), move to (x2, y2), release.
    async drag(context, x1, y1, x2, y2) {
      await activate(context);
      await pointer(context, [
        { type: "pointerMove", x: Math.round(x1), y: Math.round(y1), origin: "viewport" },
        { type: "pointerDown", button: 0 },
        { type: "pointerMove", x: Math.round(x2), y: Math.round(y2), origin: "viewport", duration: 200 },
        { type: "pointerUp", button: 0 },
      ]);
      await sleep(150);
    },
    /// Hover then click at (x, y) inside the iframe matching `selector`. Synthesized pointer
    /// events sent to the top page don't reach out-of-process iframes in Firefox, so they are
    /// dispatched in the iframe's own browsing context.
    async clickInFrame(context, selector, x, y, hover) {
      const src = await evaluate(context, `document.querySelector(${JSON.stringify(selector)}).src`);
      const tree = await send("browsingContext.getTree", { root: context });
      const child = tree.contexts[0].children.find((c) => c.url === src)?.context;
      if (!child) throw new Error("frame context not found for " + selector);
      await activate(context);
      const steps = [];
      if (hover) steps.push({ type: "pointerMove", x: Math.round(hover.x), y: Math.round(hover.y), origin: "viewport" }, { type: "pause", duration: 200 });
      steps.push({ type: "pointerMove", x: Math.round(x), y: Math.round(y), origin: "viewport" },
        { type: "pointerDown", button: 0 }, { type: "pointerUp", button: 0 });
      await pointer(child, steps);
      await sleep(150);
    },
    async screenshot(context) {
      return Buffer.from((await send("browsingContext.captureScreenshot", { context })).data, "base64");
    },
    /// Fires the extension's Alt+Shift+M command, as the user would.
    /// Presses the default maximize shortcut, as a user would.
    async toggleMaximize(context) {
      await this.key(context, "m", ["Alt", "Shift"]);
      return null;
    },
    extensionEval: null, // Firefox automation can't open moz-extension:// pages
    async closePage(context) { await send("browsingContext.close", { context }).catch(() => {}); },
    async close() {
      try { await send("browser.close"); } catch {}
      ws.close();
      await sleep(1000);
      proc.kill();
    },
  };
}
