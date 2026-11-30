/// Message protocol between background, popup and content scripts.
/// Messages are plain objects `{ kind: string, ... }` so they survive structured cloning.
///
/// Maximize flow:
///   popup/shortcut -> background: ToggleMaximize
///   background -> frame 0:        GetStatus            (already maximized? then Restore)
///   background -> all frames:     QueryCandidates      (each frame scores its best video)
///   frames -> background:         Candidate            (scores of its videos, best first;
///                                                       frameId comes from the sender)
///   one candidate (or "ask" off):
///   background -> chosen frame:   Maximize {index}     (frame maximizes that video and asks
///                                                       its parent to maximize the <iframe>,
///                                                       recursively, via window.postMessage)
///   several candidates:
///   background -> all frames:     PickerActivate       (listen for 1-9 / Enter / Esc; top frame shows a banner)
///   background -> frames w/ video: PickerShow {items}  (draw numbered boxes over the videos)
///   frame -> background:          PickerChoose/Cancel  (click or key in any frame)
///   background -> all frames:     PickerChoose/Hide    (owner of that number maximizes; all hide)
///
///   "⤢ maximize this video" on the speed overlay:
///   frame -> background:          RequestDirectMaximize
///   background -> all frames:     PrepareToken         (restore anything, accept this token)
///   background -> that frame:     DirectMaximize
///
///   background -> all frames:     Restore
module VideoHelper.Messages

open Fable.Core.JsInterop

[<RequireQualifiedAccess>]
module Kind =
    [<Literal>]
    let ToggleMaximize = "toggle-maximize"

    [<Literal>]
    let GetStatus = "get-status"

    [<Literal>]
    let QueryCandidates = "query-candidates"

    [<Literal>]
    let Candidate = "candidate"

    [<Literal>]
    let Maximize = "maximize"

    [<Literal>]
    let Restore = "restore"

    [<Literal>]
    let RequestRestore = "request-restore"

    [<Literal>]
    let PickerActivate = "picker-activate"

    [<Literal>]
    let PickerShow = "picker-show"

    [<Literal>]
    let PickerChoose = "picker-choose"

    [<Literal>]
    let PickerCancel = "picker-cancel"

    [<Literal>]
    let PickerHide = "picker-hide"

    [<Literal>]
    let RequestDirectMaximize = "request-direct-maximize"

    [<Literal>]
    let PrepareToken = "prepare-token"

    [<Literal>]
    let DirectMaximize = "direct-maximize"

    [<Literal>]
    let SetSpeed = "set-speed"

    /// Run a speed/seek action in every frame that has media.
    [<Literal>]
    let KeyAction = "key-action"

    /// From a frame without media: please broadcast this KeyAction to the tab's other frames.
    [<Literal>]
    let RelayKeyAction = "relay-key-action"

let create (kind: string) (fields: (string * obj) list) : obj = createObj (("kind" ==> kind) :: fields)

let kindOf (m: obj) : string =
    if isNull m then
        ""
    else
        match (m?kind: obj) with
        | :? string as s -> s
        | _ -> ""

let str (m: obj) (k: string) : string =
    match (m?(k): obj) with
    | :? string as s -> s
    | _ -> ""

let num (m: obj) (k: string) : float =
    match (m?(k): obj) with
    | :? float as f -> f
    | _ -> nan

let flag (m: obj) (k: string) : bool =
    match (m?(k): obj) with
    | :? bool as b -> b
    | _ -> false

/// Prefix for window.postMessage strings between content scripts in nested frames.
let frameMessagePrefix = "video-helper:maximize-frame:"
