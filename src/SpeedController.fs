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
      mutable Dispose: unit -> unit }

let mutable private settings = Settings.defaults
let mutable private lastSpeed = 1.0
let mutable private hidden = false
let mutable private relay: Action -> float -> unit = fun _ _ -> ()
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
  white-space: nowrap; user-select: none; cursor: default;
  pointer-events: auto; transition: opacity 0.15s;
}
.ctl:hover { opacity: 1 !important; }
.speed { min-width: 3.4em; text-align: center; font-variant-numeric: tabular-nums; }
.buttons { display: none; gap: 3px; }
.ctl:hover .buttons { display: inline-flex; }
button {
  all: unset; cursor: pointer; padding: 1px 7px; border-radius: 4px;
  background: rgba(255, 255, 255, 0.14); font: inherit; color: inherit;
}
button:hover { background: rgba(255, 255, 255, 0.32); }
.hidden, .tiny { display: none !important; }
.hidden.flash { display: inline-flex !important; opacity: 1 !important; }
"""

let private fmt = formatSpeed

let private isTracked (m: HTMLMediaElement) =
    controllers.Exists(fun c -> obj.ReferenceEquals(c.Media, m))

// ---- Overlay --------------------------------------------------------------

let private updateLabel (c: Controller) =
    c.Label |> Option.iter (fun l -> l.textContent <- fmt c.Media.playbackRate)

let private applyVisibility (c: Controller) =
    c.Panel
    |> Option.iter (fun p ->
        p.classList.toggle ("hidden", hidden) |> ignore
        p?style?opacity <- string settings.Opacity)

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
    | Display -> ()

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

let hasMedia () =
    prune ()
    controllers.Count > 0

let runAction (action: Action) (value: float) =
    if action = Display then
        if hasMedia () then toggleHidden ()
    else
        targets () |> Array.iter (applyAction action value)

let setSpeedAll (rate: float) =
    targets () |> Array.iter (fun c -> setRate c rate true)

// ---- Page-initiated rate changes ----------------------------------------

let private onRateChange (c: Controller) =
    let m = c.Media
    let r = m.playbackRate

    if abs (r - c.Expected) > 0.001 then
        let playing = not m.paused && m.readyState >= 3.0
        // Sites (e.g. when loading the next video) often reset the rate to 1. Revert that
        // when remembering speed, unless the page is fighting back in a loop.
        let now = JS.Constructors.Date.now ()

        if now - c.RevertWindowStart > 2000.0 then
            c.RevertWindowStart <- now
            c.RevertCount <- 0

        let wantRevert = settings.ForceSpeed || (settings.RememberSpeed && not playing)

        if wantRevert && c.RevertCount < 8 then
            c.RevertCount <- c.RevertCount + 1
            trySetRate m c.Expected
        else
            // A change made while playing is almost always the user using the site's own menu.
            c.Expected <- r
            if settings.RememberSpeed && playing then rememberLastSpeed (clampSpeed r)

    updateLabel c

let private onLoadOrPlay (c: Controller) =
    if settings.RememberSpeed then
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
        button "»" "Advance" (act Advance)
        button "×" "Hide controller" toggleHidden

        for ev in stopEvents do
            panel.addEventListener (ev, (fun e -> e.stopPropagation ()))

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
              Dispose = ignore }

        let handlers: (string * (Event -> unit)) list =
            [ "ratechange", (fun _ -> onRateChange c)
              "loadedmetadata", (fun _ -> onLoadOrPlay c)
              "play", (fun _ -> onLoadOrPlay c) ]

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

        if settings.RememberSpeed then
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

let private onMutations (records: obj[]) =
    let mutable removed = false

    for r in records do
        for n in arrayFrom<Node> r?addedNodes do
            if n.nodeType = 1.0 then scan n

        if (r?removedNodes?length: int) > 0 then removed <- true

    if removed then prune ()

let private onKeyDown (e: KeyboardEvent) =
    if not (e.ctrlKey || e.altKey || e.metaKey) && not (DomUtil.isEditableTarget e) then
        let key = normalizeKey e.key

        match settings.Bindings |> Array.tryFind (fun b -> b.Key = key) with
        | Some b ->
            if hasMedia () then
                runAction b.Action b.Value
                e.preventDefault ()
                e.stopPropagation ()
            elif DomUtil.hasChildFrames () then
                // The video may be in an iframe, which does not receive our key events.
                relay b.Action b.Value
        | None -> ()

let updateSettings (s: Settings) =
    let audioChanged = s.AudioSupport <> settings.AudioSupport
    settings <- s
    controllers |> Seq.iter applyVisibility
    if audioChanged && s.AudioSupport then scan document

let updateLastSpeed (r: float) = lastSpeed <- r

let start
    (s: Settings)
    (initialSpeed: float)
    (relayAction: Action -> float -> unit)
    (onMaximizeThis: HTMLMediaElement -> unit)
    =
    settings <- s
    lastSpeed <- initialSpeed
    hidden <- s.StartHidden
    relay <- relayAction
    maximizeThis <- onMaximizeThis
    observer <- newMutationObserver (System.Action<obj[], obj>(fun records _ -> onMutations records))
    observe document
    scan document
    window.addEventListener ("keydown", (fun e -> onKeyDown (e :?> KeyboardEvent)), true)
    window.addEventListener ("resize", (fun _ -> repositionAll ()))
    document.addEventListener ("fullscreenchange", (fun _ -> repositionAll ()))
