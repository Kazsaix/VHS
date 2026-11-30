/// Toolbar popup: maximize/restore button plus quick speed controls.
module VideoHelper.Popup

open Browser
open Browser.Types
open Fable.Core.JsInterop
open VideoHelper.Interop
open VideoHelper.Messages
open VideoHelper.Settings

let private byId (id: string) : HTMLElement = document.getElementById id
let private setStatus (text: string) = (byId "status").textContent <- text

let private unavailable () =
    for el in arrayFrom<HTMLButtonElement> (document.querySelectorAll "button") do
        el.disabled <- true

    setStatus "Video Helper can't run on this page."

let private showShortcut () =
    async {
        let! commands = api.commands.getAll () |> awaitPromise

        let shortcut =
            commands
            |> Array.tryFind (fun c -> c.name = Some "toggle-maximize")
            |> Option.bind (fun c -> c.shortcut)
            |> Option.filter (fun s -> s <> "")

        (byId "shortcut").textContent <-
            match shortcut with
            | Some s -> "Shortcut: " + s
            | None -> "No keyboard shortcut set"
    }

let private start () =
    async {
        (byId "options").addEventListener (
            "click",
            fun e ->
                e.preventDefault ()
                fireAndForget (api.runtime.openOptionsPage ())
                window.close ()
        )

        startSafe (showShortcut ())

        let! settings = Settings.load ()
        let! speed = Settings.loadLastSpeed ()
        let showSpeed (r: float) = (byId "speed").textContent <- formatSpeed r
        showSpeed speed
        Settings.onLastSpeedChanged showSpeed

        let! tabs = api.tabs.query (createObj [ "active" ==> true; "currentWindow" ==> true ]) |> awaitPromise

        match tabs |> Array.tryHead |> Option.bind (fun t -> t.id) with
        | None -> unavailable ()
        | Some tabId ->
            let toTab (msg: obj) = fireAndForget (api.tabs.sendMessage (tabId, msg))

            let presets = byId "presets"

            for p in settings.Presets do
                let b = document.createElement "button"
                b.textContent <- string p + "×"

                b.addEventListener (
                    "click",
                    fun _ ->
                        toTab (create Kind.SetSpeed [ "rate" ==> p ])
                        showSpeed p
                        startSafe (Settings.saveLastSpeed p)
                )

                presets.appendChild b |> ignore

            let stepButton (id: string) (action: Action) =
                (byId id).addEventListener (
                    "click",
                    fun _ ->
                        toTab (
                            create
                                Kind.KeyAction
                                [ "action" ==> Action.id action; "value" ==> valueFor settings action ]
                        )
                )

            stepButton "slower" Slower
            stepButton "faster" Faster
            stepButton "rewind" Rewind
            stepButton "advance" Advance

            let maximize = byId "maximize"

            maximize.addEventListener (
                "click",
                fun _ ->
                    startSafe (
                        async {
                            let! r =
                                api.runtime.sendMessage (create Kind.ToggleMaximize [ "tabId" ==> tabId ])
                                |> awaitPromise

                            match str r "result" with
                            | "maximized"
                            | "restored"
                            | "choosing"
                            | "cancelled" -> window.close ()
                            | "no-video" -> setStatus "No video found on this page."
                            | _ -> unavailable ()
                        }
                    )
            )

            let! status =
                async {
                    try
                        return!
                            api.tabs.sendMessage (tabId, create Kind.GetStatus [], createObj [ "frameId" ==> 0 ])
                            |> awaitPromise
                    with _ ->
                        return null
                }

            if isNull status then
                unavailable ()
            elif flag status "maximized" then
                maximize.textContent <- "Restore video"
    }

startSafe (start ())
