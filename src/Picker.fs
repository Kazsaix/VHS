/// "Which video?" chooser, shown when a page has several candidate videos.
/// Each frame draws numbered boxes over its own candidates; the top frame shows the banner.
/// Choices go through the background so a key pressed in one frame can pick a video in another.
module VideoHelper.Picker

open Fable.Core
open Fable.Core.JsInterop
open Browser
open Browser.Types
open VideoHelper.Interop

let private css =
    """
:host { all: initial; }
.box {
  position: fixed; box-sizing: border-box; pointer-events: auto; cursor: pointer;
  border: 3px solid #3b82f6; border-radius: 6px; background: rgba(37, 99, 235, 0.22);
  display: flex; align-items: center; justify-content: center; flex-direction: column; gap: 6px;
  font: 600 15px/1.2 system-ui, -apple-system, "Segoe UI", sans-serif; color: #fff;
  text-shadow: 0 1px 3px rgba(0, 0, 0, 0.8); transition: background 0.1s;
}
.box:hover { background: rgba(37, 99, 235, 0.45); border-color: #93c5fd; }
.num {
  min-width: 48px; height: 48px; padding: 0 8px; box-sizing: border-box; border-radius: 24px;
  background: #2563eb; display: flex; align-items: center; justify-content: center;
  font-size: 26px; text-shadow: none; box-shadow: 0 2px 8px rgba(0, 0, 0, 0.5);
}
.caption { background: rgba(0, 0, 0, 0.6); padding: 3px 8px; border-radius: 4px; text-shadow: none; }
.banner {
  position: fixed; top: 12px; left: 50%; transform: translateX(-50%); pointer-events: auto;
  background: rgba(17, 24, 39, 0.94); color: #fff; padding: 10px 16px; border-radius: 8px;
  font: 14px/1.4 system-ui, -apple-system, "Segoe UI", sans-serif; box-shadow: 0 4px 16px rgba(0, 0, 0, 0.4);
  white-space: nowrap;
}
.banner b { color: #93c5fd; }
kbd { font: inherit; border: 1px solid #6b7280; border-radius: 4px; padding: 0 5px; }
"""

type private Item =
    { Index: int
      Number: int
      Box: HTMLElement }

let mutable private token = ""
let mutable private total = 0
let mutable private host: HTMLElement option = None
let mutable private root: Node = null
let mutable private items: Item list = []
let mutable private rafId = 0.0
let mutable private chooseFn: string -> int -> unit = fun _ _ -> ()
let mutable private cancelFn: string -> unit = fun _ -> ()

let isActive () = token <> ""

let private make (tag: string) (cls: string) (text: string) =
    let e = document.createElement tag
    if cls <> "" then e.className <- cls
    if text <> "" then e.textContent <- text
    e

let private stopEvents (el: HTMLElement) =
    for ev in [ "click"; "dblclick"; "mousedown"; "mouseup"; "pointerdown"; "pointerup"; "touchstart"; "contextmenu" ] do
        el.addEventListener (ev, (fun e -> e.stopPropagation ()))

let private ensureHost () =
    match host with
    | Some h -> h
    | None ->
        let h = document.createElement "video-helper-picker"

        h.setAttribute (
            "style",
            "all: initial !important; position: fixed !important; inset: 0 !important; display: block !important; "
            + "z-index: 2147483647 !important; pointer-events: none !important;"
        )

        root <- h?attachShadow (createObj [ "mode" ==> "closed" ])
        root.appendChild (make "style" "" css) |> ignore
        document.documentElement.appendChild h |> ignore
        host <- Some h
        h

/// Keep boxes on top of their videos while the page scrolls or re-lays out.
let rec private track () =
    for it in items do
        match Maximizer.candidateAt it.Index with
        | Some v ->
            let r = DomUtil.rect v
            let s: obj = it.Box?style
            s?left <- string r.left + "px"
            s?top <- string r.top + "px"
            s?width <- string r.width + "px"
            s?height <- string r.height + "px"
        | None -> it.Box?style?display <- "none"

    rafId <- window.requestAnimationFrame (fun _ -> track ())

let hide () =
    host |> Option.iter (fun h -> h.remove ())
    host <- None
    items <- []
    token <- ""
    total <- 0
    window.cancelAnimationFrame rafId

/// Picker started somewhere in this tab: listen for keys; the top frame shows the banner.
let activate (tok: string) (count: int) =
    if token <> tok then
        hide ()
        token <- tok
        total <- count

        if DomUtil.isTopFrame () then
            let h = ensureHost ()
            let banner = make "div" "banner" ""
            let maxKey = min count 9
            banner.appendChild (make "b" "" "Choose a video to maximize: ") |> ignore
            banner.appendChild (document.createTextNode ("click it or press ")) |> ignore
            banner.appendChild (make "kbd" "" (if maxKey > 1 then "1–" + string maxKey else "1")) |> ignore
            banner.appendChild (document.createTextNode (" · ")) |> ignore
            banner.appendChild (make "kbd" "" "Enter") |> ignore
            banner.appendChild (document.createTextNode (" = suggested · ")) |> ignore
            banner.appendChild (make "kbd" "" "Esc") |> ignore
            banner.appendChild (document.createTextNode (" cancels")) |> ignore
            stopEvents banner
            root.appendChild banner |> ignore
            h.setAttribute ("data-count", string count)

/// Draw numbered boxes over this frame's candidates. `entries` = (candidate index, number).
let show (tok: string) (count: int) (entries: (int * int)[]) =
    activate tok count
    let h = ensureHost ()

    items <-
        [ for (index, number) in entries do
              if (Maximizer.candidateAt index).IsSome then
                  let box = make "div" "box" ""
                  box.appendChild (make "div" "num" (string number)) |> ignore

                  box.appendChild (make "div" "caption" (if number = 1 then "Suggested · click to maximize" else "Click to maximize"))
                  |> ignore

                  stopEvents box
                  box.addEventListener ("click", (fun e -> e.preventDefault (); chooseFn token number))
                  root.appendChild box |> ignore
                  yield { Index = index; Number = number; Box = box } ]

    h.setAttribute ("data-boxes", string items.Length)
    window.cancelAnimationFrame rafId
    track ()

/// A choice was made (in any frame). The frame that owns that number maximizes it.
let choose (tok: string) (number: int) =
    if tok = token then
        let owned = items |> List.tryFind (fun it -> it.Number = number)
        hide ()
        owned |> Option.iter (fun it -> Maximizer.onMaximize tok it.Index)

let private onKeyDown (e: KeyboardEvent) =
    if isActive () && not (e.ctrlKey || e.altKey || e.metaKey) then
        let handled =
            match e.key with
            | "Escape" ->
                cancelFn token
                true
            | "Enter" ->
                chooseFn token 1
                true
            | k when k.Length = 1 && k >= "1" && k <= "9" && int k <= total ->
                chooseFn token (int k)
                true
            | _ -> false

        if handled then
            e.preventDefault ()
            e.stopImmediatePropagation ()

let start (onChoose: string -> int -> unit) (onCancel: string -> unit) =
    chooseFn <- onChoose
    cancelFn <- onCancel
    window.addEventListener ("keydown", (fun e -> onKeyDown (e :?> KeyboardEvent)), true)
