/// Background script (service worker on Chromium, event page on Firefox).
/// Coordinates maximizing across frames and handles the keyboard command.
/// Holds no persistent state (the 250 ms candidate collection aside), so it is fine for the
/// browser to stop it at any time — even while the user takes their time in the picker.
module VideoHelper.Background

open System.Collections.Generic
open Fable.Core.JsInterop
open VideoHelper.Interop
open VideoHelper.Messages

/// A video another frame reported: (frameId, index within that frame, score).
type private Candidate = { FrameId: float; Index: int; Score: float }

/// token -> candidates reported by frames for an in-flight maximize.
let private pending = Dictionary<string, ResizeArray<Candidate>>()

/// Videos scoring below this fraction of the best one (thumbnails, previews) aren't offered.
let private minRelativeScore = 0.05

let private sendToFrame (tabId: float) (frameId: float) (msg: obj) =
    api.tabs.sendMessage (tabId, msg, createObj [ "frameId" ==> frameId ])

let private broadcast (tabId: float) (msg: obj) =
    fireAndForget (api.tabs.sendMessage (tabId, msg))

/// Ask the user which video: number candidates best-first and let each frame draw its boxes.
let private startPicker (tabId: float) (token: string) (ranked: Candidate[]) =
    broadcast tabId (create Kind.PickerActivate [ "token" ==> token; "total" ==> ranked.Length ])

    let frameIds = ResizeArray<float>()

    for c in ranked do
        if not (frameIds.Contains c.FrameId) then frameIds.Add c.FrameId

    for frameId in frameIds do
        let items = ResizeArray<obj>()

        ranked
        |> Array.iteri (fun i c ->
            if c.FrameId = frameId then
                items.Add(createObj [ "index" ==> c.Index; "number" ==> i + 1 ]))

        fireAndForget (
            sendToFrame
                tabId
                frameId
                (create Kind.PickerShow [ "token" ==> token; "total" ==> ranked.Length; "items" ==> items ])
        )

/// Returns "maximized", "choosing", "restored", "cancelled", "no-video" or "unavailable".
let private toggleMaximize (tabId: float) : Async<string> =
    async {
        let! status =
            async {
                try
                    return! sendToFrame tabId 0.0 (create Kind.GetStatus []) |> awaitPromise
                with _ ->
                    return null
            }

        if isNull status then
            return "unavailable" // no content script: browser-internal page, store, PDF viewer…
        elif flag status "maximized" then
            broadcast tabId (create Kind.Restore [])
            return "restored"
        elif flag status "picking" then
            broadcast tabId (create Kind.PickerHide [])
            return "cancelled"
        else
            let! settings = Settings.load ()
            let token = randomId ()
            let found = ResizeArray()
            pending.[token] <- found
            broadcast tabId (create Kind.QueryCandidates [ "token" ==> token ])
            // Frames answer with separate messages; give them a moment.
            do! Async.Sleep 250
            pending.Remove token |> ignore

            let ranked = found.ToArray() |> Array.sortByDescending (fun c -> c.Score)

            let ranked =
                match Array.tryHead ranked with
                | Some best -> ranked |> Array.filter (fun c -> c.Score >= best.Score * minRelativeScore)
                | None -> ranked

            if ranked.Length = 0 then
                return "no-video"
            elif ranked.Length = 1 || not settings.AskWhichVideo then
                let best = ranked.[0]

                fireAndForget (
                    sendToFrame tabId best.FrameId (create Kind.Maximize [ "token" ==> token; "index" ==> best.Index ])
                )

                return "maximized"
            else
                startPicker tabId token ranked
                return "choosing"
    }

/// "⤢" on a specific video: make every frame accept a fresh token first, so the parent
/// frames recognise the request when the video's frame asks them to maximize its <iframe>.
let private directMaximize (tabId: float) (frameId: float) =
    async {
        let token = randomId ()
        broadcast tabId (create Kind.PrepareToken [ "token" ==> token ])
        do! Async.Sleep 150
        fireAndForget (sendToFrame tabId frameId (create Kind.DirectMaximize [ "token" ==> token ]))
    }

let private onMessage (msg: obj) (sender: MessageSender) (respond: obj -> unit) : bool =
    let senderTab = sender.tab |> Option.bind (fun t -> t.id)

    match kindOf msg with
    | Kind.ToggleMaximize ->
        let tabId = num msg "tabId"

        startSafe (
            async {
                let! result = toggleMaximize tabId
                respond (createObj [ "result" ==> result ])
            }
        )

        true // respond asynchronously
    | Kind.Candidate ->
        match senderTab, sender.frameId, pending.TryGetValue(str msg "token") with
        | Some _, Some frameId, (true, found) ->
            arrayFrom<float> msg?scores
            |> Array.iteri (fun i score -> found.Add { FrameId = frameId; Index = i; Score = score })
        | _ -> ()

        false
    | Kind.PickerChoose ->
        senderTab
        |> Option.iter (fun tabId ->
            broadcast tabId (create Kind.PickerChoose [ "token" ==> str msg "token"; "number" ==> num msg "number" ]))

        false
    | Kind.PickerCancel ->
        senderTab |> Option.iter (fun tabId -> broadcast tabId (create Kind.PickerHide []))
        false
    | Kind.RequestDirectMaximize ->
        match senderTab, sender.frameId with
        | Some tabId, Some frameId -> startSafe (directMaximize tabId frameId)
        | _ -> ()

        false
    | Kind.RequestRestore ->
        senderTab |> Option.iter (fun tabId -> broadcast tabId (create Kind.Restore []))
        false
    | Kind.RelayKeyAction ->
        senderTab
        |> Option.iter (fun tabId ->
            broadcast
                tabId
                (create Kind.KeyAction [ "action" ==> str msg "action"; "value" ==> num msg "value" ]))

        false
    | _ -> false

let private onCommand (name: string) =
    if name = "toggle-maximize" then
        startSafe (
            async {
                let! tabs =
                    api.tabs.query (createObj [ "active" ==> true; "currentWindow" ==> true ])
                    |> awaitPromise

                match tabs |> Array.tryHead |> Option.bind (fun t -> t.id) with
                | Some tabId ->
                    let! _ = toggleMaximize tabId
                    ()
                | None -> ()
            }
        )

// Listeners must be registered synchronously at start-up (service worker rule).
api.runtime.onMessage.addListener (MessageListener(fun msg sender respond -> onMessage msg sender respond))
api.commands.onCommand.addListener (System.Action<string>(onCommand))
