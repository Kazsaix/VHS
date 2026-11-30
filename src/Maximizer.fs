/// Makes the main video fill the browser window (not OS fullscreen): the video's player
/// container is pinned over the viewport and everything else on the page is hidden.
///
/// Everything is done with one data attribute plus an injected stylesheet, so restoring
/// is just removing both. Attribute + !important stylesheet (rather than inline styles)
/// survives page scripts that rewrite `element.style` or `className`.
module VideoHelper.Maximizer

open Fable.Core.JsInterop
open Browser
open Browser.Types
open VideoHelper.Interop
open VideoHelper.DomUtil

let private attr = "data-video-helper-max"
let private styleMarker = "data-video-helper-style"

/// `:not(#a):not(#b)` never excludes anything but gives every rule the specificity of two
/// IDs, so player CSS such as JW Player's `.jwplayer.jw-flag-aspect-mode { height: auto !important }`
/// can't override ours.
let private css =
    """
[data-video-helper-max="target"] {
  position: fixed !important; inset: 0 !important;
  top: 0 !important; left: 0 !important; right: 0 !important; bottom: 0 !important;
  width: 100vw !important; height: 100vh !important;
  min-width: 0 !important; min-height: 0 !important; max-width: none !important; max-height: none !important;
  margin: 0 !important; padding: 0 !important; border: 0 !important; border-radius: 0 !important;
  box-sizing: border-box !important; transform: none !important; translate: none !important;
  scale: none !important; rotate: none !important; z-index: 2147483647 !important;
  background: #000 !important; visibility: visible !important; opacity: 1 !important;
}
[data-video-helper-max="fill"], [data-video-helper-max="video"] {
  width: 100% !important; height: 100% !important; top: 0 !important; left: 0 !important;
  min-width: 0 !important; min-height: 0 !important; max-width: none !important; max-height: none !important;
  margin: 0 !important; padding: 0 !important; transform: none !important;
  visibility: visible !important;
}
[data-video-helper-max="video"], video[data-video-helper-max="target"] {
  object-fit: contain !important; background: #000 !important;
}
[data-video-helper-max="ancestor"] {
  transform: none !important; translate: none !important; scale: none !important; rotate: none !important;
  filter: none !important; backdrop-filter: none !important; perspective: none !important;
  contain: none !important; will-change: auto !important; clip-path: none !important;
  mask: none !important; overflow: visible !important; z-index: 2147483647 !important;
  content-visibility: visible !important; container-type: normal !important;
  visibility: visible !important; opacity: 1 !important;
}
html[data-video-helper-max="ancestor"], body[data-video-helper-max="ancestor"] {
  overflow: hidden !important;
}
[data-video-helper-max="hidden"] { visibility: hidden !important; }
/* A bare <video> maximized on its own: keep its speed controller (a sibling) above it. */
video[data-video-helper-max="target"] { z-index: 2147483646 !important; }
[data-video-helper-max="overlay"] { visibility: visible !important; z-index: 2147483647 !important; }
"""
        .Replace("\"]", "\"]:not(#vh-boost-a):not(#vh-boost-b)")

type private Applied =
    { Marked: ResizeArray<Element>
      Styles: ResizeArray<Element> }

let mutable private applied: Applied option = None
/// Token of the current maximize request (from QueryCandidates); a child frame must echo
/// it before we maximize its <iframe>, so a page cannot trigger this on its own.
let mutable private currentToken = ""

let isMaximized () = applied.IsSome

let private skipTags =
    [| "HEAD"; "SCRIPT"; "STYLE"; "LINK"; "META"; "TITLE"; "NOSCRIPT"; "TEMPLATE"; "BASE" |]

let restore () =
    match applied with
    | Some a ->
        for el in a.Marked do
            el.removeAttribute attr

        for s in a.Styles do
            s.remove ()

        applied <- None
        dispatchResize ()
    | None -> ()

/// Put our stylesheet into the document or shadow root that contains `el`.
let private ensureStyle (a: Applied) (el: Element) =
    let root: Node = el?getRootNode ()

    let already =
        a.Styles |> Seq.exists (fun s -> obj.ReferenceEquals(s?getRootNode (), root))

    if not already then
        let style = document.createElement "style"
        style.setAttribute (styleMarker, "")
        style.textContent <- css

        let parent: Node =
            if root.nodeType = 9.0 then
                let d: Document = unbox root
                if isNull d.head then upcast d.documentElement else upcast d.head
            else
                root

        parent.appendChild style |> ignore
        a.Styles.Add style

let private apply (target: Element) (inner: Element list) =
    restore ()

    let a =
        { Marked = ResizeArray()
          Styles = ResizeArray() }

    let mark (el: Element) (role: string) =
        el.setAttribute (attr, role)
        a.Marked.Add el
        ensureStyle a el

    mark target "target"

    for el in inner do
        mark el (if el.tagName = "VIDEO" then "video" else "fill")

    // Walk up to <html>: neutralise anything on the path that could trap a fixed
    // element (transform, filter, contain, z-index stacking), and hide all siblings.
    let isMarked (el: Element) = a.Marked |> Seq.exists (fun m -> obj.ReferenceEquals(m, el))
    let mutable cur = target
    let mutable go = true

    while go do
        let siblingParent: Node = cur.parentNode

        if not (isNull siblingParent) then
            for sib in arrayFrom<Element> (siblingParent?children: obj) do
                if not (obj.ReferenceEquals(sib, cur)) && not (Array.contains sib.tagName skipTags) && not (isMarked sib) then
                    // The video's own speed controller sits right before it.
                    let isOwnOverlay =
                        sib.localName = "video-helper-controller" && obj.ReferenceEquals(sib.nextElementSibling, target)

                    mark sib (if isOwnOverlay then "overlay" else "hidden")

        match parentAcrossShadow cur with
        | Some p ->
            mark p "ancestor"
            cur <- p
        | None -> go <- false

    applied <- Some a
    // Many players (YouTube etc.) re-layout their controls on resize.
    dispatchResize ()
    Fable.Core.JS.setTimeout dispatchResize 150 |> ignore

// ---- Choosing the video ---------------------------------------------------

let private findVideos () : HTMLVideoElement[] =
    allElements document (fun el -> el.tagName = "VIDEO") |> Array.map unbox

/// Bigger, visible, playing, loaded videos score higher. 0 = not a candidate.
let private score (v: HTMLVideoElement) =
    let r = rect v

    if r.width < 80.0 || r.height < 60.0 then
        0.0
    else
        let visW = max 0.0 ((min r.right window.innerWidth) - (max r.left 0.0))
        let visH = max 0.0 ((min r.bottom window.innerHeight) - (max r.top 0.0))
        let s = visW * visH + 0.1 * r.width * r.height
        let s = if not v.paused then s * 2.0 else s
        let s = if v.readyState >= 1.0 then s else s * 0.5
        s

/// At least partly inside the viewport and not hidden by CSS (visibility, opacity, display),
/// e.g. not a background video in an inactive carousel slide.
let private isOnScreen (v: HTMLVideoElement) =
    let r = rect v

    let inViewport =
        r.right > 0.0 && r.bottom > 0.0 && r.left < window.innerWidth && r.top < window.innerHeight

    let shown =
        isNull v?checkVisibility // Chrome 121+, Firefox 125+
        || (v?checkVisibility (createObj [ "opacityProperty" ==> true; "visibilityProperty" ==> true ]): bool)

    inViewport && shown

/// All candidate videos in this frame, best first. Only videos you can actually see are
/// offered; if there are none, any sizeable video is (e.g. one scrolled out of view).
let private rankVideos () =
    let all =
        findVideos ()
        |> Array.map (fun v -> v, score v)
        |> Array.filter (fun (_, s) -> s > 0.0)
        |> Array.sortByDescending snd

    match all |> Array.filter (fun (v, _) -> isOnScreen v) with
    | [||] -> all
    | visible -> visible

/// Is `outer` roughly the same box as `inner`? Allows a control bar below/above the video.
let private similar (inner: ClientRect) (outer: ClientRect) =
    let tolW = max 16.0 (inner.width * 0.06)
    let tolSmall = max 16.0 (inner.height * 0.06)
    let tolBar = max 24.0 (inner.height * 0.25)

    abs (outer.width - inner.width) <= tolW
    && abs (outer.left - inner.left) <= tolW
    && outer.height - inner.height <= tolBar
    && inner.height - outer.height <= tolSmall
    && inner.top - outer.top <= tolBar
    && outer.top - inner.top <= tolSmall

/// Walk up from the video while ancestors are the same size: the top-most such
/// element is the player (so the site's own controls stay visible). Collapsed wrappers
/// (zero height because everything inside is absolutely positioned, or display: contents)
/// are passed through, up to 3 in a row.
/// Returns (target, elements between target and video, including the video).
let private findPlayer (video: Element) : Element * Element list =
    let vr = rect video
    let chain = ResizeArray<Element>([ video ])
    let mutable top = 0
    let mutable collapsedRun = 0
    let mutable cur = video
    let mutable go = true

    while go do
        match parentAcrossShadow cur with
        | Some p when p.tagName <> "BODY" && p.tagName <> "HTML" ->
            let pr = rect p
            chain.Add p
            cur <- p

            if similar vr pr then
                top <- chain.Count - 1
                collapsedRun <- 0
            elif (pr.width < 1.0 || pr.height < 1.0) && collapsedRun < 3 then
                collapsedRun <- collapsedRun + 1
            else
                go <- false
        | _ -> go <- false

    chain.[top], [ for i in 0 .. top - 1 -> chain.[i] ]

// ---- Message handlers ----------------------------------------------------

let private notifyParent (token: string) =
    if not (isTopFrame ()) then
        window.parent.postMessage (Messages.frameMessagePrefix + token, "*")

/// Candidates from the last query, best first; indices are what the background refers to.
let mutable private candidates: HTMLVideoElement[] = [||]
/// Video whose "maximize this video" button was clicked, waiting for DirectMaximize.
let mutable private directTarget: Element option = None

let candidateAt (index: int) : Element option =
    if index >= 0 && index < candidates.Length && (candidates.[index]?isConnected: bool) then
        Some(upcast candidates.[index])
    else
        None

let private maximizeElement (token: string) (video: Element) =
    let target, inner = findPlayer video
    apply target inner
    notifyParent token

/// Background asks every frame for its candidates. Returns their scores, best first.
let onQuery (token: string) : float[] =
    currentToken <- token
    let ranked = rankVideos ()
    candidates <- ranked |> Array.map fst
    ranked |> Array.map snd

/// Background (or the picker) chose candidate `index` of this frame.
let onMaximize (token: string) (index: int) =
    candidateAt index |> Option.iter (maximizeElement token)

/// The user asked for this specific video (⤢ button). The background will answer with
/// PrepareToken (all frames) and then DirectMaximize (this frame).
let requestDirect (video: Element) = directTarget <- Some video

let onPrepareToken (token: string) =
    restore ()
    currentToken <- token

let onDirectMaximize (token: string) =
    match directTarget with
    | Some v when (v?isConnected: bool) && token = currentToken ->
        directTarget <- None
        maximizeElement token v
    | _ -> directTarget <- None

/// A child frame maximized its video; maximize the <iframe> that holds it.
let private onWindowMessage (e: MessageEvent) =
    match e.data with
    | :? string as data when data.StartsWith Messages.frameMessagePrefix ->
        let token = data.Substring Messages.frameMessagePrefix.Length

        if token <> "" && token = currentToken then
            let frames =
                allElements document (fun el -> el.tagName = "IFRAME" || el.tagName = "FRAME")

            frames
            |> Array.tryFind (fun f -> obj.ReferenceEquals(f?contentWindow, e.source))
            |> Option.iter (fun frame ->
                apply frame []
                notifyParent token)
    | _ -> ()

let start (requestRestore: unit -> unit) =
    window.addEventListener ("message", (fun e -> onWindowMessage (e :?> MessageEvent)))

    window.addEventListener (
        "keydown",
        (fun e ->
            let k = e :?> KeyboardEvent

            if k.key = "Escape" && isMaximized () && not (isEditableTarget e) then
                requestRestore ()),
        true
    )
