# VideoHelpers (VHS)

A small, self-built browser extension for HTML5 video, written in F# and compiled to JavaScript with
[Fable](https://fable.io). It works in Firefox and in Chromium-based browsers (Chrome, Edge, Brave, Vivaldi…).

- **Speed control.** A small speed label sits on each video; hover it to get buttons. Keyboard shortcuts
  change the speed and seek. Inspired by Video Speed Controller. **Live streams are left alone** (see below).
- **Maximize in window.** A video fills the browser window (not OS fullscreen) and the rest of the page is
  hidden. The player's own controls stay usable. Works for videos inside embedded/cross-origin iframes.
  **If a page has several videos, you choose which one.** Inspired by Universal Video Maximizer.

It never updates itself. You build it from this source and load it yourself, and it only changes when you
rebuild it.

## Using it

| Key | Action |
| --- | --- |
| <kbd>S</kbd> / <kbd>D</kbd> | slower / faster (±0.1) |
| <kbd>R</kbd> | reset to 1.0× (press again to go back) |
| <kbd>G</kbd> | preferred speed 1.8× (press again to go back) |
| <kbd>Z</kbd> / <kbd>X</kbd> | rewind / advance 10 s |
| <kbd>V</kbd> | show/hide the on-video controller |
| <kbd>Alt</kbd>+<kbd>Shift</kbd>+<kbd>M</kbd> | maximize / restore (asks which video if there are several) |
| <kbd>Esc</kbd> | restore a maximized video, or cancel choosing |

**Choosing a video.** If a page has more than one sizeable video, maximizing shows a numbered outline over
each one. Click a video or press its number. <kbd>Enter</kbd> takes number 1, the suggested video (the
largest, preferring one that's playing), and <kbd>Esc</kbd> cancels. Tiny previews and thumbnails (under 5% of
the largest video's score) aren't offered. With only one candidate, it maximizes immediately. You can also
skip the chooser by pressing **⤢** on a video's speed controller, which maximizes that video. Turn off
"let me choose" in Settings to always take the largest video.

**The on-video controller.** Click the speed number to step through a list of speeds: 0.5× → 1× → 2× → 3× →
0.5× by default. From a speed that isn't in the list, it goes to the next listed speed up. Change the list (or
empty it to turn clicking off) under *Click the speed on a video to cycle through* in Settings. If the
controller covers something, hover it and drag the speed number (or the **⠿** handle at its right end) to
anywhere inside the video. It keeps its relative place when the video is resized or maximized.
Double-click **⠿** to put it back in the corner. The position is kept for that video while the page is open.

- Letter keys work with or without Shift (useful when a site already uses the lowercase key). Shortcuts are
  ignored while you type in a text field.
- The **toolbar button** opens a popup with *Maximize video*, −/+ and rewind/advance buttons, and one-click
  speed presets.
- **Settings** (*Settings…* in the popup, or the extension's options in the browser's extension manager):
  **all keyboard shortcuts in one list**, including maximize. Reassign or add keys, including combinations
  such as Ctrl/Alt/Shift/Meta + key (press them in the key box), and play/pause and mute. Also: step sizes,
  remember the last speed, stop sites from changing the speed, allow speed control on live streams, mute ads,
  "let me choose" for maximize, controller opacity, popup presets, the speeds that clicking the controller cycles through, and sites where the speed controller is
  disabled. (Maximize used to be a browser-level shortcut. It now lives here, and saved settings from older
  versions get Alt+Shift+M added automatically.)
- Shortcuts work on any page with a video, including inside embedded iframes, but not while the focus is in
  the browser's address bar or a text field.

**Ads on YouTube and Twitch.** Ads are muted while they play, and the sound comes back when the content
resumes. A video you'd muted yourself stays muted. The controller shows "AD · muted" meanwhile. Detection
uses the markers the players themselves set (YouTube's `ad-showing` player class, Twitch's "Ad" label), so it
also works for YouTube and Twitch players embedded on other sites. The sound stays off for the whole ad,
even if the player turns it back on. If either site changes those markers, the selectors are in one table at
the top of `src/AdMute.fs`. Turn this off with **"Mute ads on YouTube and Twitch"** in Settings.

**Live streams.** Speeding up a live stream only runs into the live edge, and live players (YouTube,
Twitch, hls.js…) nudge the speed themselves to stay near it. So on a live stream, by default:

- the controller shows **● LIVE** instead of a speed, and its − / + buttons are hidden;
- S, D, R, G and the popup's speed buttons do nothing, and the key goes to the site instead;
- your remembered speed isn't applied, and the player's own speed changes aren't undone;
- seeking, play/pause, mute and maximize still work.

A video counts as live if its duration is infinite (native HLS, dash.js, Shaka, Twitch), if its duration
keeps growing while it plays (hls.js's default mode), or if the player marks it as live (JW Player, Video.js,
YouTube, media-chrome, or site wrappers such as `.is-livestream`). Tick **"Allow speed control on live
streams"** in Settings to control live streams like any other video.

## Building

Requirements: the [.NET SDK](https://dotnet.microsoft.com/download) (8 or newer; 10 used here) and
[Node.js](https://nodejs.org) 22 or newer.

```sh
npm ci                # installs the one build dependency (esbuild), exact version from package-lock.json
npm run build         # F# -> JS (Fable) -> bundles -> dist/chrome and dist/firefox
npm run package       # same, plus dist/videohelpers-<browser>-<version>.zip
```

`npm run build` runs `dotnet tool restore` and `dotnet fable` for you. The icons are already in
`static/icons/`. To regenerate them, run `python3 scripts/make_icons.py` (standard library only).

## Installing your build

### Chromium (Chrome, Edge, Brave, …)

1. Open `chrome://extensions` (or `edge://extensions`) and turn on **Developer mode**.
2. Click **Load unpacked** and select the `dist/chrome` folder.

It stays installed across restarts. To update it after changing the code, run `npm run build` and click the
reload ↻ icon on the extension's card.

### Firefox

Release Firefox only permanently installs add-ons signed by Mozilla. Pick one of these:

- **Sign it yourself, privately (recommended).** Run `npm run package` and upload
  `dist/videohelpers-firefox-<version>.zip` at <https://addons.mozilla.org/developers/> as **"On your own"**
  (unlisted). Mozilla signs it, usually within minutes. It isn't published, and it won't auto-update because
  the manifest has no `update_url`. Install the signed `.xpi` you download. Bump `version` in
  `static/manifest.json` for each new upload.
- **Firefox Developer Edition / Nightly / ESR:** set `xpinstall.signatures.required` to `false` in
  `about:config`, then install the zip via `about:addons` → ⚙ → *Install Add-on From File*.
- **For testing:** `about:debugging#/runtime/this-firefox` → *Load Temporary Add-on* → pick
  `dist/firefox/manifest.json`. It is removed when Firefox restarts.

The add-on ID is set in `static/manifest.json` (`browser_specific_settings.gecko.id`). Keep it the same so
your settings carry over between versions.

## Security and privacy

- **Permissions:** `storage` only, plus a content script on all sites (it has to run on every page to find
  videos). It doesn't request `tabs`, history, or network access.
- **No network access.** The code has no `fetch`, XHR, WebSocket, `eval`, or remote code. Settings are stored
  in `storage.local` only (not synced).
- **Readable output.** The shipped JavaScript isn't minified, so you can read exactly what runs. Compare
  `dist/*/content.js` with the F# in `src/`.
- **No `innerHTML`.** The on-video controller is built with DOM calls inside a closed shadow root, so pages
  can't style or read it. This also works on sites that enforce Trusted Types, such as YouTube.
- **Pinned build dependencies.** Fable (`dotnet-tools.json`) and its two NuGet packages (`Fable.Core`,
  `Fable.Browser.Dom`) are pinned to exact versions, with a lock file (`src/packages.lock.json`). The only npm
  dependency is `esbuild`, which has no dependencies of its own. It is pinned exactly, with
  `package-lock.json`, and `.npmrc` disables install scripts. These are only used to build; none of them
  ships in the extension except Fable's small runtime library, which gets bundled into the output JS.

## How it works

```
src/
  Interop.fs          hand-written bindings for the few WebExtension APIs used
  Settings.fs         settings type, defaults, validation, storage
  Messages.fs         message protocol between background, popup and content scripts
  DomUtil.fs          DOM helpers (shadow-DOM-aware tree walking, etc.)
  Live.fs             live-stream detection
  SpeedController.fs  overlay, speed/seek actions, remembered speed, sites that reset the speed
  Maximizer.fs        ranking candidate videos, finding the player around one, filling the window
  Picker.fs           the "which video?" chooser overlay
  Keys.fs             all keyboard shortcuts (speed, seek, maximize…), on every page
  AdMute.fs           muting YouTube/Twitch ads
  Content.fs          content script entry (every frame)
  Background.fs       background entry: maximize coordination, keyboard command
  Popup.fs, Options.fs
static/               manifest, HTML, CSS, icons
scripts/build.mjs     Fable -> esbuild -> dist/<browser> (+ zips)
tests/                end-to-end tests in real browsers
```

**Maximize.** Every frame ranks its visible videos (by visible area, preferring playing and loaded ones) and
reports them to the background script, which either picks the only candidate or asks every frame to draw
its part of the chooser. The frame that owns the chosen video walks up from it to find the player element
(the highest ancestor about the same size as the video, passing through zero-height wrappers, so the site's
own controls stay visible) and pins it over the viewport. Elements around it are hidden, and ancestors are stripped of anything that would trap a fixed
element (transforms, filters, `contain`). If the video is in an iframe, the frame asks its parent to do the
same to the `<iframe>` element. This repeats up to the top page and is authenticated with a one-time token.
Everything uses one data attribute and an injected stylesheet, so restoring just removes both. The stylesheet's
selectors carry ID-level specificity so player CSS such as JW Player's `height: auto !important` can't
override them.

**Remembered speed.** Only speeds you choose with VideoHelpers (keys, the controller, the popup) become the
remembered speed. Sites often reset the speed to 1× when loading the next video. Many sites, YouTube among
them, reuse one `<video>` element for every video, so each new source starts again from the remembered speed.
VideoHelpers undoes page speed changes while a video is loading or paused, and for a moment after a new video
starts playing. A change made later while the video is playing (for example, through the site's own speed menu)
is kept for that video only. While a YouTube or Twitch ad plays (detected as for ad muting), the player's
speed is left alone, and the remembered speed comes back after the ad. "Stop websites from changing the
speed" undoes every change. A loop guard stops it from fighting a page forever.

The content script starts as the page starts loading, so the controller and the remembered speed are in place
before the first frame plays. If a page removes the controller or moves the video to another element, the
controller is put back next to the video.

## Tests

End-to-end tests load the built extension into real, headless browsers with a throwaway profile and drive
them like a user would. They need no npm packages: they speak the DevTools protocol (Chromium) and WebDriver
BiDi (Firefox) directly, which are the same protocols Playwright uses. Playwright itself can't load extensions
into Firefox.

```sh
node tests/fetch-players.mjs    # once: download the pinned player libraries (test-only, hash-verified)
tests/run-from-wsl.sh           # offline suite, Edge + Firefox (uses the Windows installs from WSL)
tests/run-from-wsl.sh --live    # the same checks on real websites (needs internet)
# elsewhere: node tests/e2e/run.mjs --browser chromium|firefox --exe <browser> [--live]
```

**Offline suite** (`tests/e2e/suite.mjs`, pages in `tests/fixtures/`, no internet access). For each player:
the overlay appears, the speed keys work, maximize fills the window with the *whole player* (not just the bare
`<video>`), the player's own controls stay visible and move to the bottom of the window, and Esc restores the
original layout. Players covered:

| Player | How it's tested |
| --- | --- |
| Plain `<video controls>` | native; also every default shortcut and keys ignored while typing |
| Video.js 8, Plyr 3, MediaElement.js 7, Clappr, media-chrome | the real libraries, pinned versions from npm (`tests/fetch-players.mjs`) |
| JW Player 8 | a **structural replica** (same markup and layout CSS) offline, since the real library needs a paid license key; the real JW Player is covered by the live suite on NBC New York |
| MSE streaming | Media Source Extensions, how hls.js, dash.js, Shaka and YouTube stream |
| Shadow DOM player | video inside a web component's open shadow root |
| Cross-origin iframe | YouTube/Vimeo-style embed, including keys pressed in the outer page |
| YouTube and Twitch ads | **replicas** of each player's ad markers (real ads can't be triggered on demand, and both sites block automated browsers): muted when the ad starts, kept muted if the player unmutes mid-ad, sound back afterwards, a video you'd muted stays muted, and the setting turns it off |
| Shortcuts | the default Alt+Shift+M maximizes and restores (all Firefox maximize tests go through it); older saved settings get it added; rebinding maximize to Ctrl+Alt+K takes effect; the settings page shows it and records key combinations |
| Live streams | MSE with infinite duration, MSE with a growing duration (hls.js style), and the JW Player replica's live flag. Each must be detected as live, keep 1.0× instead of the remembered speed, pass speed keys through to the site, and leave the player's own speed changes alone. Every other player is checked *not* to be mistaken for live |

Plus a page with four videos (two in the page, one in a cross-origin iframe, one tiny preview). It checks
that the chooser appears, that numbers, clicks, <kbd>Enter</kbd> and <kbd>Esc</kbd> work, that ⤢ maximizes a
specific video (including inside the iframe), and that the "let me choose" setting off picks the largest.

**Live suite** (`tests/e2e/live.mjs`) runs the same speed and maximize checks on the real pages listed in
`tests/live-sites.json`. It reports which player library actually wraps the video and saves screenshots to
`build/e2e-shots/`. It includes NBC New York's video page and 24/7 live stream, both on the real JW Player
(`"live": true` marks a live stream, whose speed control must be off). Add the sites you watch to that file. A live failure can be
the site (consent walls, bot detection, layout changes), so check the screenshot.

## Known limitations

- Videos inside *closed* shadow roots, or players drawn to `<canvas>`, can't be found.
- Keyboard shortcuts act on videos in the focused frame. If that frame has no video but contains iframes, the
  key is forwarded to the other frames, and the page still receives the key too.
- The speed controller doesn't run on browser-internal pages or extension stores (browsers block extensions
  there).
