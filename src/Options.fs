/// Options page.
module VideoHelper.Options

open System
open Browser
open Browser.Types
open VideoHelper.Interop
open VideoHelper.Settings

let private byId<'T> (id: string) : 'T = unbox (document.getElementById id)
let private checkbox (id: string) : HTMLInputElement = byId id

type private Row =
    { Row: HTMLElement
      Action: HTMLSelectElement
      KeyInput: HTMLInputElement
      ValueInput: HTMLInputElement
      mutable Key: string
      mutable Mods: Modifiers }

let private rows = ResizeArray<Row>()

let private setStatus (text: string) (isError: bool) =
    let s: HTMLElement = byId "status"
    s.textContent <- text
    s.className <- if isError then "error" else "ok"

    if not isError then
        Fable.Core.JS.setTimeout (fun () -> if s.textContent = text then s.textContent <- "") 2500
        |> ignore

let private addRow (b: Binding) =
    let tbody: HTMLElement = unbox (document.querySelector "#bindings tbody")
    let tr = document.createElement "tr"
    let cell () = tr.appendChild (document.createElement "td") :?> HTMLElement

    let select: HTMLSelectElement = unbox (document.createElement "select")

    for a in Action.all do
        let o: HTMLOptionElement = unbox (document.createElement "option")
        o.value <- Action.id a
        o.textContent <- Action.label a
        o.selected <- (a = b.Action)
        select.appendChild o |> ignore

    let key: HTMLInputElement = unbox (document.createElement "input")
    key.readOnly <- true
    key.className <- "key"
    key.value <- if b.Key = "" then "" else displayBinding b.Key b.Mods
    key.title <- "Click, then press a key or a combination such as Alt+Shift+M"

    let value: HTMLInputElement = unbox (document.createElement "input")
    value.``type`` <- "number"
    value.step <- "any"
    value.min <- "0"
    value.value <- string b.Value

    let remove = document.createElement "button"
    remove.textContent <- "Remove"

    let row =
        { Row = tr
          Action = select
          KeyInput = key
          ValueInput = value
          Key = b.Key
          Mods = b.Mods }

    let syncValueState () =
        match Action.ofId select.value with
        | Some a when Action.hasValue a -> value.disabled <- false
        | _ ->
            value.disabled <- true
            value.value <- ""

    select.addEventListener (
        "change",
        fun _ ->
            syncValueState ()

            match Action.ofId select.value with
            | Some a when Action.hasValue a && value.value = "" -> value.value <- string (Action.defaultValue a)
            | _ -> ()
    )

    key.addEventListener (
        "keydown",
        fun e ->
            let k = e :?> KeyboardEvent

            match k.key with
            | "Tab" when not (k.ctrlKey || k.altKey || k.metaKey) -> ()
            | "Shift"
            | "Control"
            | "Alt"
            | "Meta"
            | "AltGraph" -> k.preventDefault ()
            | pressed ->
                k.preventDefault ()
                // Shift only counts together with Ctrl/Alt/Meta: on its own it just picks the
                // character (and plain letter shortcuts work with or without Shift).
                let mods =
                    { Ctrl = k.ctrlKey
                      Alt = k.altKey
                      Shift = k.shiftKey && (k.ctrlKey || k.altKey || k.metaKey)
                      Meta = k.metaKey }

                row.Mods <- mods
                row.Key <- keyName (hasModifiers mods) pressed k.code
                key.value <- displayBinding row.Key row.Mods
    )

    remove.addEventListener (
        "click",
        fun _ ->
            tr.remove ()
            rows.Remove row |> ignore
    )

    syncValueState ()
    (cell ()).appendChild select |> ignore
    (cell ()).appendChild key |> ignore
    (cell ()).appendChild value |> ignore
    (cell ()).appendChild remove |> ignore
    tbody.appendChild tr |> ignore
    rows.Add row

let private render (s: Settings) =
    (checkbox "rememberSpeed").``checked`` <- s.RememberSpeed
    (checkbox "forceSpeed").``checked`` <- s.ForceSpeed
    (checkbox "liveSpeedControl").``checked`` <- s.LiveSpeedControl
    (checkbox "audioSupport").``checked`` <- s.AudioSupport
    (checkbox "startHidden").``checked`` <- s.StartHidden
    (checkbox "askWhichVideo").``checked`` <- s.AskWhichVideo
    (checkbox "muteAds").``checked`` <- s.MuteAds
    (byId<HTMLInputElement> "opacity").value <- string s.Opacity
    (byId<HTMLInputElement> "presets").value <- String.Join(", ", s.Presets |> Array.map string)
    (byId<HTMLInputElement> "cycleSpeeds").value <- String.Join(", ", s.CycleSpeeds |> Array.map string)
    (byId<HTMLTextAreaElement> "disabledSites").value <- String.Join("\n", s.DisabledSites)

    for r in rows do
        r.Row.remove ()

    rows.Clear()
    s.Bindings |> Array.iter addRow

let private parseFloat (s: string) =
    match Double.TryParse(s.Trim()) with
    | true, v when not (Double.IsNaN v) -> Some v
    | _ -> None

/// A comma-separated list of speeds; None if any entry isn't a positive number.
let private readSpeedList (id: string) : float[] option =
    let parts =
        (byId<HTMLInputElement> id).value.Split(',')
        |> Array.map (fun p -> p.Trim())
        |> Array.filter (fun p -> p <> "")

    let speeds = parts |> Array.choose parseFloat |> Array.filter (fun v -> v > 0.0)
    if speeds.Length = parts.Length then Some(speeds |> Array.map clampSpeed) else None

let private read () : Result<Settings, string> =
    let presets = readSpeedList "presets"
    let cycleSpeeds = readSpeedList "cycleSpeeds"

    let bindings =
        rows
        |> Seq.map (fun r ->
            match Action.ofId r.Action.value with
            | None -> Error "Unknown action"
            | Some a ->
                if r.Key = "" then
                    Error("Choose a key for \"" + Action.label a + "\".")
                elif not (Action.hasValue a) then
                    Ok { Action = a; Key = r.Key; Value = 0.0; Mods = r.Mods }
                else
                    match parseFloat r.ValueInput.value with
                    | Some v when v > 0.0 -> Ok { Action = a; Key = r.Key; Value = v; Mods = r.Mods }
                    | _ -> Error("\"" + Action.label a + "\" needs a positive value."))
        |> Seq.toArray

    let firstError = bindings |> Array.tryPick (function Error e -> Some e | Ok _ -> None)
    let okBindings = bindings |> Array.choose (function Ok b -> Some b | Error _ -> None)

    let duplicate =
        okBindings
        |> Array.countBy (fun b -> displayBinding b.Key b.Mods)
        |> Array.tryFind (fun (_, n) -> n > 1)

    match firstError, duplicate, presets, cycleSpeeds with
    | Some e, _, _, _ -> Error e
    | None, Some(k, _), _, _ -> Error("The shortcut \"" + k + "\" is used more than once.")
    | None, None, None, _ -> Error "Popup speeds must be numbers, e.g. 1, 1.5, 2."
    | None, None, _, None -> Error "Speeds to cycle through must be numbers, e.g. 0.5, 1, 2, 3."
    | None, None, Some presets, Some cycleSpeeds ->
        let opacity =
            parseFloat (byId<HTMLInputElement> "opacity").value
            |> Option.defaultValue defaults.Opacity

        Ok
            { RememberSpeed = (checkbox "rememberSpeed").``checked``
              ForceSpeed = (checkbox "forceSpeed").``checked``
              LiveSpeedControl = (checkbox "liveSpeedControl").``checked``
              AudioSupport = (checkbox "audioSupport").``checked``
              StartHidden = (checkbox "startHidden").``checked``
              AskWhichVideo = (checkbox "askWhichVideo").``checked``
              MuteAds = (checkbox "muteAds").``checked``
              Opacity = opacity |> max 0.1 |> min 1.0
              Presets = presets
              CycleSpeeds = cycleSpeeds
              DisabledSites =
                (byId<HTMLTextAreaElement> "disabledSites").value.Split('\n')
                |> Array.map (fun s -> s.Trim())
                |> Array.filter (fun s -> s <> "")
              Bindings = okBindings }

let private start () =
    async {
        let! s = Settings.load ()
        render s

        (byId<HTMLElement> "addBinding").addEventListener (
            "click",
            fun _ ->
                addRow
                    { Action = Faster
                      Key = ""
                      Value = Action.defaultValue Faster
                      Mods = noMods }
        )

        (byId<HTMLElement> "save").addEventListener (
            "click",
            fun _ ->
                match read () with
                | Error e -> setStatus e true
                | Ok s ->
                    startSafe (
                        async {
                            do! Settings.save s
                            render s
                            setStatus "Saved." false
                        }
                    )
        )

        (byId<HTMLElement> "defaults").addEventListener (
            "click",
            fun _ ->
                render defaults
                setStatus "Defaults restored. Click Save to keep them." false
        )
    }

startSafe (start ())
