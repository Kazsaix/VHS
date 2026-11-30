/// Content script entry point (runs in every frame of every page).
module VideoHelper.Content

open Fable.Core.JsInterop
open Browser
open VideoHelper.Interop
open VideoHelper.Messages

let private send (msg: obj) = fireAndForget (api.runtime.sendMessage msg)

let private onMessage (msg: obj) (respond: obj -> unit) : bool =
    match kindOf msg with
    | Kind.QueryCandidates ->
        let token = str msg "token"
        let scores = Maximizer.onQuery token

        if scores.Length > 0 then
            send (create Kind.Candidate [ "token" ==> token; "scores" ==> ResizeArray(scores) ])
    | Kind.Maximize -> Maximizer.onMaximize (str msg "token") (int (num msg "index"))
    | Kind.Restore ->
        Picker.hide ()
        Maximizer.restore ()
    | Kind.GetStatus ->
        respond (createObj [ "maximized" ==> Maximizer.isMaximized (); "picking" ==> Picker.isActive () ])
    | Kind.PickerActivate -> Picker.activate (str msg "token") (int (num msg "total"))
    | Kind.PickerShow ->
        let entries =
            arrayFrom<obj> msg?items |> Array.map (fun it -> int (num it "index"), int (num it "number"))

        Picker.show (str msg "token") (int (num msg "total")) entries
    | Kind.PickerChoose -> Picker.choose (str msg "token") (int (num msg "number"))
    | Kind.PickerHide -> Picker.hide ()
    | Kind.PrepareToken ->
        Picker.hide ()
        Maximizer.onPrepareToken (str msg "token")
    | Kind.DirectMaximize -> Maximizer.onDirectMaximize (str msg "token")
    | Kind.SetSpeed -> SpeedController.setSpeedAll (num msg "rate")
    | Kind.KeyAction ->
        match Settings.Action.ofId (str msg "action") with
        | Some a -> SpeedController.runAction a (num msg "value") |> ignore
        | None -> ()
    | _ -> ()

    false

let private start () =
    async {
        // Register the message listener first so a click on the toolbar always works.
        api.runtime.onMessage.addListener (MessageListener(fun msg _ respond -> onMessage msg respond))
        Maximizer.start (fun () -> send (create Kind.RequestRestore []))

        Picker.start
            (fun token number -> send (create Kind.PickerChoose [ "token" ==> token; "number" ==> number ]))
            (fun token -> send (create Kind.PickerCancel [ "token" ==> token ]))

        let! settings = Settings.load ()
        let! lastSpeed = Settings.loadLastSpeed ()
        let speedEnabled = not (Settings.isSiteDisabled settings window.location.hostname)

        // Shortcuts and ad muting run on every page; only the speed controller can be disabled per site.
        Keys.start
            settings
            (fun () -> send (create Kind.ToggleMaximize []))
            (fun action value ->
                send (create Kind.RelayKeyAction [ "action" ==> Settings.Action.id action; "value" ==> value ]))

        if speedEnabled then
            SpeedController.start settings lastSpeed (fun video ->
                if Maximizer.isMaximized () then
                    send (create Kind.RequestRestore [])
                else
                    Maximizer.requestDirect video
                    send (create Kind.RequestDirectMaximize []))

            Settings.onLastSpeedChanged SpeedController.updateLastSpeed

        AdMute.start settings.MuteAds

        Settings.onSettingsChanged (fun s ->
            Keys.updateSettings s
            AdMute.updateSettings s.MuteAds
            if speedEnabled then SpeedController.updateSettings s)
    }

startSafe (start ())
