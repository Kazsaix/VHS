/// Playback-speed controller: a small overlay on each video plus keyboard shortcuts.
module VideoHelper.SpeedController

open System
open Fable.Core
open Fable.Core.JsInterop
open Browser
open Browser.Types
open VideoHelper.Interop
open VideoHelper.Settings

type Controller =
    { Media: HTMLMediaElement
      mutable Host: HTMLElement option
      mutable Panel: HTMLElement option
      mutable Label: HTMLElement option
      mutable Top: float
      mutable Left: float
      /// The rate we set (or accepted); a differing ratechange came from the page.
      mutable Expected: float
      /// Speed to return to when toggling Reset / Preferred.
      mutable PrevRate: float
      mutable RevertCount: int
      mutable RevertWindowStart: float
      /// Live-stream detection state; Live is re-evaluated as the media loads and plays.
      LiveTracker: Live.Tracker
      mutable Live: bool
      /// Short note shown instead of the speed, e.g. "AD · muted".
      mutable Badge: string option
      /// Where the user dragged the overlay: its top-left corner as a fraction of the video's
      /// width and height (None: the default spot at the top-left corner).
      mutable Pos: (float * float) option
      /// A new source is loading: the page's speed changes are undone until it has been playing a moment.
      mutable FreshSource: bool
      /// Until this time (ms), speed changes by the page are undone even while playing.
      mutable SettleUntil: float
      /// Times we put a removed or moved overlay back, and since when (to stop if the page keeps removing it).
      mutable Reinserts: int
      mutable ReinsertWindowStart: float
      mutable Dispose: unit -> unit }

let mutable private settings = Settings.defaults
let mutable private lastSpeed = 1.0
let mutable private hidden = false
let mutable private maximizeThis: HTMLMediaElement -> unit = ignore
let mutable private saveTimer = 0
let private controllers = ResizeArray<Controller>()

let private overlayCss =
    """
.ctl {
  position: absolute; top: 0; left: 0; margin: 10px;
  display: inline-flex; align-items: center; gap: 3px;
  padding: 3px 6px; border-radius: 6px;
  background: rgba(0, 0, 0, 0.75); color: #fff;
  font: 600 13px/1.25 system-ui, -apple-system, "Segoe UI", sans-serif;
  white-space: nowrap; user-select: none; cursor: move; touch-action: none;
  pointer-events: auto; transition: opacity 0.15s;
}
.ctl:hover { opacity: 1 !important; }
.speed { min-width: 3.4em; text-align: center; font-variant-numeric: tabular-nums; }
.ctl.cycles .speed { cursor: pointer; }
.grip { padding: 1px 3px; opacity: 0.8; }
.ctl.dragging, .ctl.dragging * { cursor: grabbing !important; }
.buttons { display: none; gap: 3px; }
.ctl:hover .buttons { display: inline-flex; }
button {
  all: unset; cursor: pointer; padding: 1px 7px; border-radius: 4px;
  background: rgba(255, 255, 255, 0.14); font: inherit; color: inherit;
}
button:hover { background: rgba(255, 255, 255, 0.32); }
.hidden, .tiny { display: none !important; }
.ctl.live .speed::before { content: "● "; color: #ef4444; }
.ctl.locked .speed-btn { display: none; }
.ctl.locked .speed { cursor: move; }
.hidden.flash { display: inline-flex !important; opacity: 1 !important; }
"""

let private fmt = formatSpeed

let private isTracked (m: HTMLMediaElement) =
    controllers.Exists(fun c -> obj.ReferenceEquals(c.Media, m))

/// Speed control is off for this media: it's a live stream and the user hasn't allowed it.
let private speedLocked (c: Controller) = c.Live && not settings.LiveSpeedControl

let private isSpeedAction =
    function
    | Slower
    | Faster
    | Reset
    | Preferred -> true
    | _ -> false

// ---- Overlay --------------------------------------------------------------

let private updateLabel (c: Controller) =
    let locked = speedLocked c

    c.Label
    |> Option.iter (fun l ->
        l.textContent <-
            match c.Badge with
            | Some text -> text
            | None when locked -> "LIVE"
            | None -> fmt c.Media.playbackRate)

    c.Host
    |> Option.iter (fun h ->
        match c.Badge with
        | Some text -> h.setAttribute ("data-badge", text)
        | None -> h.removeAttribute "data-badge")

    let cycles = settings.CycleSpeeds.Length > 0 && not locked

    c.Panel
    |> Option.iter (fun p ->
        p.classList.toggle ("live", c.Live) |> ignore
        p.classList.toggle ("locked", locked) |> ignore
        p.classList.toggle ("cycles", cycles) |> ignore)

    c.Label
    |> Option.iter (fun l ->
        l.title <-
            if cycles then
                "Click: next speed ("
                + String.Join(", ", settings.CycleSpeeds |> Array.map (fun r -> string r + "×"))
                + ") · drag: move"
            else
                "Drag to move")

    c.Host
    |> Option.iter (fun h -> if c.Live then h.setAttribute ("data-live", "") else h.removeAttribute "data-live")

let private applyVisibility (c: Controller) =
    c.Panel
    |> Option.iter (fun p ->
        p.classList.toggle ("hidden", hidden) |> ignore
        p?style?opacity <- string settings.Opacity)

/// The overlay's default spot is this far in from the video's top-left corner (CSS margin).
let private panelMargin = 10.0

/// Apply the dragged position, keeping the whole panel inside the video.
let private placePanel (c: Controller) =
    match c.Panel with
    | Some panel ->
        match c.Pos with
        | Some(fx, fy) ->
            let vr = DomUtil.rect c.Media
            let pr = DomUtil.rect panel

            if vr.width > 0.0 && pr.width > 0.0 then
                let x = fx * vr.width |> min (vr.width - pr.width) |> max 0.0
                let y = fy * vr.height |> min (vr.height - pr.height) |> max 0.0

                panel?style?transform <-
                    "translate(" + string (x - panelMargin) + "px, " + string (y - panelMargin) + "px)"
        | None -> panel?style?transform <- ""
    | None -> ()

/// Keep the overlay at the video's top-left corner. The host is a sibling of the
/// video, so it shares its containing block; we correct by the measured offset.
let private reposition (c: Controller) =
    match c.Host, c.Panel with
    | Some host, Some panel when (host?isConnected: bool) ->
        let vr = DomUtil.rect c.Media
        panel.classList.toggle ("tiny", vr.width < 120.0 || vr.height < 60.0) |> ignore

        if vr.width > 0.0 then
            let hr = DomUtil.rect host
            let dy = vr.top - hr.top
            let dx = vr.left - hr.left

            if abs dy > 0.5 || abs dx > 0.5 then
                c.Top <- c.Top + dy
                c.Left <- c.Left + dx
                host?style?setProperty ("top", string c.Top + "px", "important")
                host?style?setProperty ("left", string c.Left + "px", "important")

            placePanel c
    | _ -> ()

let private repositionAll () = controllers |> Seq.iter reposition

/// Briefly show a hidden overlay so the new speed is visible.
let private flash (c: Controller) =
    c.Panel
    |> Option.iter (fun p ->
        if hidden then
            p.classList.add "flash"
            JS.setTimeout (fun () -> p.classList.remove "flash") 1200 |> ignore)

let private toggleHidden () =
    hidden <- not hidden
    controllers |> Seq.iter applyVisibility

// ---- Speed ----------------------------------------------------------------

let private rememberLastSpeed (r: float) =
    lastSpeed <- r
    JS.clearTimeout saveTimer
    saveTimer <- JS.setTimeout (fun () -> startSafe (Settings.saveLastSpeed r)) 400

let private trySetRate (m: HTMLMediaElement) (r: float) =
    try
        m.playbackRate <- r
    with _ ->
        ()

let private setRate (c: Controller) (rate: float) (fromUser: bool) =
    let r = clampSpeed rate
    c.Expected <- r

    if abs (c.Media.playbackRate - r) > 0.0001 then
        trySetRate c.Media r

    updateLabel c

    if fromUser then
        rememberLastSpeed r
        flash c

let private toggleTo (c: Controller) (target: float) =
    let cur = c.Media.playbackRate

    if abs (cur - target) < 0.001 then
        if abs (c.PrevRate - target) > 0.001 then
            setRate c c.PrevRate true
    else
        c.PrevRate <- cur
        setRate c target true

/// Clicking the speed label: step to the next of the user's cycle speeds.
let private cycleSpeed (c: Controller) =
    if speedLocked c then
        flash c
    else
        nextCycleSpeed settings.CycleSpeeds c.Media.playbackRate
        |> Option.iter (fun r -> setRate c r true)

let private playMedia (m: HTMLMediaElement) : unit =
    emitJsStatement m "$0.play()?.catch?.(() => {})"

let private applyAction (action: Action) (value: float) (c: Controller) =
    let m = c.Media

    match action with
    | Slower -> setRate c (m.playbackRate - value) true
    | Faster -> setRate c (m.playbackRate + value) true
    | Reset
    | Preferred -> toggleTo c value
    | Rewind -> m.currentTime <- max 0.0 (m.currentTime - value)
    | Advance ->
        let t = m.currentTime + value
        let d = m.duration

        m.currentTime <-
            if Double.IsNaN d || Double.IsInfinity d then t
            else min t d
    | Pause -> if m.paused then playMedia m else m.pause ()
    | Mute -> m.muted <- not m.muted
    | Display
    | Maximize -> () // handled elsewhere (Keys / Maximizer)

let private prune () =
    let gone = controllers |> Seq.filter (fun c -> not (c.Media?isConnected: bool)) |> Seq.toArray

    for c in gone do
        c.Dispose()
        controllers.Remove c |> ignore

/// Keyboard and popup actions go to playing media, or to all media if none is playing.
let private targets () =
    prune ()
    let playing = controllers |> Seq.filter (fun c -> not c.Media.paused) |> Seq.toArray
    if playing.Length > 0 then playing else controllers.ToArray()

/// Show a short note instead of the speed on this media's controller (None: back to normal).
let setBadge (m: HTMLMediaElement) (text: string option) =
    controllers
    |> Seq.tryFind (fun c -> obj.ReferenceEquals(c.Media, m))
    |> Option.iter (fun c ->
        let adEnded = c.Badge.IsSome && text.IsNone
        c.Badge <- text

        // The player may have changed the speed for the ad; go back to the remembered one.
        if adEnded && settings.RememberSpeed && not (speedLocked c) then
            c.Expected <- lastSpeed
            trySetRate c.Media lastSpeed

        updateLabel c)

let hasMedia () =
    prune ()
    controllers.Count > 0

/// Run a keyboard/popup action. Returns false if nothing acted on it (e.g. a speed key on a
/// live stream), so the key can go to the page instead.
let runAction (action: Action) (value: float) : bool =
    if action = Display then
        hasMedia () && (toggleHidden (); true)
    else
        let ts = targets ()

        if isSpeedAction action then
            let locked, unlocked = ts |> Array.partition speedLocked
            locked |> Array.iter flash // shows "LIVE" if the controller is hidden
            unlocked |> Array.iter (applyAction action value)
            unlocked.Length > 0
        else
            ts |> Array.iter (applyAction action value)
            ts.Length > 0

let setSpeedAll (rate: float) =
    targets ()
    |> Array.iter (fun c -> if speedLocked c then flash c else setRate c rate true)

// ---- Live streams -----------------------------------------------------------

let private updateLive (c: Controller) =
    let wasLive = c.Live
    c.Live <- Live.isLive c.LiveTracker c.Media

    if c.Live && not wasLive && not settings.LiveSpeedControl then
        // Undo a remembered speed we applied before we knew this was live.
        let m = c.Media

        if abs (m.playbackRate - 1.0) > 0.001 && abs (m.playbackRate - c.Expected) < 0.001 then
            trySetRate m 1.0

        c.Expected <- 1.0
    elif wasLive && not c.Live && settings.RememberSpeed then
        // Only looked live for a moment (e.g. a stream whose duration wasn't set yet).
        c.Expected <- lastSpeed
        trySetRate c.Media lastSpeed

    updateLabel c

// ---- Page-initiated rate changes ----------------------------------------

let private onRateChange (c: Controller) =
    let m = c.Media
    let r = m.playbackRate

    if speedLocked c then
        // Live: the player adjusts the rate itself (catching up to the live edge). Leave it.
        c.Expected <- r
    elif c.Badge.IsSome then
        // An ad is playing: let the player have its way (the speed comes back after the ad).
        c.Expected <- r
    elif abs (r - c.Expected) > 0.001 then
        let now = JS.Constructors.Date.now ()
        // Just after a new video starts, sites (and the browser, when loading) set the speed
        // themselves; undo that when remembering speed. Later, while playing, a change is
        // almost always the user using the site's own menu: keep it for this video.
        let settling = not m.paused && m.readyState >= 3.0 && now < c.SettleUntil
        let playing = not m.paused && m.readyState >= 3.0 && not settling

        if now - c.RevertWindowStart > 2000.0 then
            c.RevertWindowStart <- now
            c.RevertCount <- 0

        let wantRevert = settings.ForceSpeed || (settings.RememberSpeed && not playing)

        if wantRevert && c.RevertCount < 8 then
            c.RevertCount <- c.RevertCount + 1
            trySetRate m c.Expected
        else
            // Not saved as the remembered speed: only speeds chosen with VideoHelpers are,
            // so a site's own change (e.g. 1× for an ad) doesn't carry over to other videos.
            c.Expected <- r

    updateLabel c

/// A new source is loading into the element (sites such as YouTube reuse one <video> for
/// every video): start again from the remembered speed, not a speed the page set for the last one.
let private onLoadStart (c: Controller) =
    c.FreshSource <- true

    if settings.RememberSpeed && not (speedLocked c) then
        c.Expected <- lastSpeed

let private onPlaying (c: Controller) =
    updateLive c

    if c.FreshSource then
        c.FreshSource <- false
        c.SettleUntil <- JS.Constructors.Date.now () + 1500.0

        if settings.RememberSpeed && not (speedLocked c) && abs (c.Media.playbackRate - c.Expected) > 0.001 then
            trySetRate c.Media c.Expected

let private onLoadOrPlay (c: Controller) =
    updateLive c

    if speedLocked c then
        c.Expected <- c.Media.playbackRate
    elif settings.RememberSpeed then
        if abs (c.Media.playbackRate - c.Expected) > 0.001 then
            trySetRate c.Media c.Expected
    else
        c.Expected <- c.Media.playbackRate

    updateLabel c
    reposition c

// ---- Attaching to media ---------------------------------------------------

let private stopEvents =
    [ "click"; "dblclick"; "mousedown"; "mouseup"; "pointerdown"; "pointerup"; "touchstart"; "touchend"; "contextmenu" ]

let private createOverlay (c: Controller) =
    let m = c.Media

    match m.parentNode with
    | null -> ()
    | parent ->
        let host = document.createElement "video-helper-controller"

        host.setAttribute (
            "style",
            "all: initial !important; position: absolute !important; top: 0px !important; left: 0px !important; "
            + "width: 0 !important; height: 0 !important; overflow: visible !important; display: block !important; "
            + "z-index: 2147483646 !important; pointer-events: none !important;"
        )

        let root: Node = host?attachShadow (createObj [ "mode" ==> "closed" ])
        // Built with createElement/textContent only (no innerHTML): works on Trusted Types pages.
        let make (tag: string) (cls: string) (text: string) =
            let e = document.createElement tag
            if cls <> "" then e.className <- cls
            e.textContent <- text
            e

        let style = make "style" "" overlayCss
        let panel = make "div" "ctl" ""
        let label = make "span" "speed" (fmt m.playbackRate)
        let buttons = make "span" "buttons" ""

        let button (text: string) (title: string) (onClick: unit -> unit) =
            let b = make "button" "" text
            b.title <- title
            b.addEventListener ("click", (fun e -> e.preventDefault (); onClick ()))
            buttons.appendChild b |> ignore

        let act a () = applyAction a (valueFor settings a) c
        // Kept first so it doesn't move when the speed text changes width.
        button "⤢" "Maximize / restore this video" (fun () -> maximizeThis m)
        button "«" "Rewind" (act Rewind)
        button "−" "Slower" (act Slower)
        button "+" "Faster" (act Faster)
        // Speed buttons are hidden on live streams (CSS .locked .speed-btn).
        let btns = buttons.querySelectorAll "button"
        for i in [ 2; 3 ] do (unbox<HTMLElement> (btns.item (float i))).classList.add "speed-btn"
        button "»" "Advance" (act Advance)
        button "×" "Hide controller" toggleHidden
        let grip = make "span" "grip" "⠿"
        grip.title <- "Drag to move the controller · double-click to put it back"
        buttons.appendChild grip |> ignore

        for ev in stopEvents do
            panel.addEventListener (ev, (fun e -> e.stopPropagation ()))

        // Dragging: press anywhere on the panel except a button. Pointer capture keeps the
        // moves coming when the pointer outruns the panel. A press that doesn't move is a
        // click: on the speed it cycles the speed, and two on the grip put the panel back.
        // (Handled on pointerup, as with capture the click event lands on the panel itself.)
        let mutable press: (float * float * float * float * float) option = None // id, x, y, left, top
        let mutable moved = false
        let mutable pressedOn: obj = null
        let mutable lastGripTap = 0.0

        panel.addEventListener (
            "pointerdown",
            fun e ->
                let pe = e :?> PointerEvent

                let onButton = (unbox<Element> e.target).tagName = "BUTTON"

                if pe.button = 0 && not onButton then
                    pe.preventDefault () // no text selection, and no mouse events for the page
                    let vr = DomUtil.rect m
                    let pr = DomUtil.rect panel
                    press <- Some(pe.pointerId, pe.clientX, pe.clientY, pr.left - vr.left, pr.top - vr.top)
                    moved <- false
                    pressedOn <- e.target
                    try
                        panel?setPointerCapture (pe.pointerId)
                    with _ ->
                        ()
        )

        panel.addEventListener (
            "pointermove",
            fun e ->
                let pe = e :?> PointerEvent

                match press with
                | Some(id, x0, y0, left, top) when id = pe.pointerId ->
                    e.stopPropagation ()
                    let dx = pe.clientX - x0
                    let dy = pe.clientY - y0

                    if not moved && (abs dx > 4.0 || abs dy > 4.0) then
                        moved <- true
                        panel.classList.add "dragging"

                    let vr = DomUtil.rect m

                    if moved && vr.width > 0.0 && vr.height > 0.0 then
                        let pr = DomUtil.rect panel
                        let x = left + dx |> min (vr.width - pr.width) |> max 0.0
                        let y = top + dy |> min (vr.height - pr.height) |> max 0.0
                        c.Pos <- Some(x / vr.width, y / vr.height)
                        placePanel c
                | _ -> ()
        )

        let endPress (e: Event) =
            let pe = e :?> PointerEvent

            match press with
            | Some(id, _, _, _, _) when id = pe.pointerId ->
                press <- None
                panel.classList.remove "dragging"

                if not moved && e.``type`` = "pointerup" then
                    if obj.ReferenceEquals(pressedOn, label) then
                        cycleSpeed c
                    elif obj.ReferenceEquals(pressedOn, grip) then
                        let now = JS.Constructors.Date.now ()

                        if now - lastGripTap < 450.0 then
                            lastGripTap <- 0.0
                            c.Pos <- None
                            placePanel c
                        else
                            lastGripTap <- now
            | _ -> ()

        panel.addEventListener ("pointerup", endPress)
        panel.addEventListener ("pointercancel", endPress)

        panel.appendChild label |> ignore
        panel.appendChild buttons |> ignore
        root.appendChild style |> ignore
        root.appendChild panel |> ignore
        parent.insertBefore (host, m) |> ignore

        c.Host <- Some host
        c.Panel <- Some panel
        c.Label <- Some label
        applyVisibility c
        reposition c

let private attach (m: HTMLMediaElement) =
    if not (isTracked m) then
        let c =
            { Media = m
              Host = None
              Panel = None
              Label = None
              Top = 0.0
              Left = 0.0
              Expected = (if settings.RememberSpeed then lastSpeed else m.playbackRate)
              PrevRate = 1.0
              RevertCount = 0
              RevertWindowStart = 0.0
              LiveTracker = Live.newTracker ()
              Live = false
              Badge = None
              Pos = None
              FreshSource = true
              SettleUntil = 0.0
              Reinserts = 0
              ReinsertWindowStart = 0.0
              Dispose = ignore }

        let handlers: (string * (Event -> unit)) list =
            [ "ratechange", (fun _ -> onRateChange c)
              "loadedmetadata", (fun _ -> onLoadOrPlay c)
              "play", (fun _ -> onLoadOrPlay c)
              "loadstart", (fun _ -> onLoadStart c)
              "playing", (fun _ -> onPlaying c)
              "durationchange",
              (fun _ ->
                  Live.onDurationChange c.LiveTracker m
                  updateLive c)
              "emptied",
              (fun _ ->
                  Live.reset c.LiveTracker
                  c.Live <- false
                  updateLabel c) ]

        for (name, h) in handlers do
            m.addEventListener (name, h)

        if m.tagName = "VIDEO" then createOverlay c

        let ro = newResizeObserver (System.Action<obj[], obj>(fun _ _ -> reposition c))
        ro?observe (m)

        c.Dispose <-
            fun () ->
                for (name, h) in handlers do
                    m.removeEventListener (name, h)

                ro?disconnect ()
                c.Host |> Option.iter (fun h -> h.remove ())

        controllers.Add c
        updateLive c

        if settings.RememberSpeed && not (speedLocked c) then
            trySetRate m c.Expected

// ---- Discovery ------------------------------------------------------------

let private observedRoots = newWeakSet<Node> ()
let mutable private observer: obj = null

let private isTrackable (el: Element) =
    el.tagName = "VIDEO" || (settings.AudioSupport && el.tagName = "AUDIO")

let private observe (root: Node) =
    if not (observedRoots.has root) then
        observedRoots.add root
        observer?observe (root, createObj [ "childList" ==> true; "subtree" ==> true ])

let private scan (root: Node) =
    DomUtil.walkElements root (fun el -> if isTrackable el then attach (unbox el)) observe

/// Put an overlay back next to its video if the page removed it or moved the video
/// elsewhere (unless the page keeps removing it: then leave it alone for a while).
let private ensureOverlay (c: Controller) =
    match c.Host with
    | Some host when (c.Media?isConnected: bool) && not (obj.ReferenceEquals(host.parentNode, c.Media.parentNode)) ->
        let now = JS.Constructors.Date.now ()

        if now - c.ReinsertWindowStart > 10000.0 then
            c.ReinsertWindowStart <- now
            c.Reinserts <- 0

        if c.Reinserts < 10 && not (isNull c.Media.parentNode) then
            c.Reinserts <- c.Reinserts + 1
            c.Media.parentNode.insertBefore (host, c.Media) |> ignore
            reposition c
    | _ -> ()

let private onMutations (records: obj[]) =
    let mutable removed = false

    for r in records do
        for n in arrayFrom<Node> r?addedNodes do
            if n.nodeType = 1.0 then scan n

        if (r?removedNodes?length: int) > 0 then removed <- true

    if removed then
        prune ()
        controllers |> Seq.iter ensureOverlay

let updateSettings (s: Settings) =
    let audioChanged = s.AudioSupport <> settings.AudioSupport
    settings <- s
    controllers |> Seq.iter (fun c -> applyVisibility c; updateLabel c)
    if audioChanged && s.AudioSupport then scan document

let updateLastSpeed (r: float) = lastSpeed <- r

let start (s: Settings) (initialSpeed: float) (onMaximizeThis: HTMLMediaElement -> unit) =
    settings <- s
    lastSpeed <- initialSpeed
    hidden <- s.StartHidden
    maximizeThis <- onMaximizeThis
    observer <- newMutationObserver (System.Action<obj[], obj>(fun records _ -> onMutations records))
    observe document
    scan document
    // We start before the page is parsed, so new elements arrive through the observer. Shadow
    // roots attached after their host was added aren't seen that way: look again once the
    // page is parsed and once it has loaded.
    document.addEventListener ("DOMContentLoaded", (fun _ -> scan document))
    window.addEventListener ("load", (fun _ -> scan document))
    window.addEventListener ("resize", (fun _ -> repositionAll ()))
    document.addEventListener ("fullscreenchange", (fun _ -> repositionAll ()))
