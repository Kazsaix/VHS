/// User settings: types, defaults, validation and persistence (storage.local only, nothing is synced).
module VideoHelper.Settings

open System
open Fable.Core
open Fable.Core.JsInterop
open VideoHelper.Interop

type Action =
    | Slower
    | Faster
    | Reset
    | Preferred
    | Rewind
    | Advance
    | Display
    | Pause
    | Mute

module Action =
    let all = [| Slower; Faster; Reset; Preferred; Rewind; Advance; Display; Pause; Mute |]

    let id =
        function
        | Slower -> "slower"
        | Faster -> "faster"
        | Reset -> "reset"
        | Preferred -> "preferred"
        | Rewind -> "rewind"
        | Advance -> "advance"
        | Display -> "display"
        | Pause -> "pause"
        | Mute -> "mute"

    let ofId (s: string) = all |> Array.tryFind (fun a -> id a = s)

    let label =
        function
        | Slower -> "Decrease speed"
        | Faster -> "Increase speed"
        | Reset -> "Reset speed (toggle)"
        | Preferred -> "Preferred speed (toggle)"
        | Rewind -> "Rewind (seconds)"
        | Advance -> "Advance (seconds)"
        | Display -> "Show/hide controller"
        | Pause -> "Play/pause"
        | Mute -> "Mute/unmute"

    let hasValue =
        function
        | Display
        | Pause
        | Mute -> false
        | _ -> true

    let defaultValue =
        function
        | Slower
        | Faster -> 0.1
        | Reset -> 1.0
        | Preferred -> 1.8
        | Rewind
        | Advance -> 10.0
        | Display
        | Pause
        | Mute -> 0.0

type Binding = { Action: Action; Key: string; Value: float }

type Settings =
    {
        /// New videos start at the last speed you chose.
        RememberSpeed: bool
        /// Undo any speed change made by the page itself.
        ForceSpeed: bool
        /// Allow speed control on live streams (off: live streams are left at the player's speed).
        LiveSpeedControl: bool
        /// Also control <audio> elements (keyboard only, no overlay).
        AudioSupport: bool
        /// Overlay starts hidden (press the display key to show it).
        StartHidden: bool
        /// Overlay opacity when not hovered, 0.1 – 1.
        Opacity: float
        /// Speed buttons shown in the toolbar popup.
        Presets: float[]
        /// Hostnames where the speed controller is disabled (subdomains included).
        DisabledSites: string[]
        /// When a page has several videos, let the user pick which one to maximize.
        AskWhichVideo: bool
        Bindings: Binding[]
    }

let minSpeed = 0.07
let maxSpeed = 16.0

let clampSpeed (r: float) =
    let r = if Double.IsNaN r then 1.0 else r
    Math.Round((r |> max minSpeed |> min maxSpeed) * 100.0) / 100.0

/// Single printable characters are compared case-insensitively, so Shift+S also triggers "s".
let normalizeKey (k: string) =
    if isNull k then ""
    elif k.Length = 1 then k.ToLowerInvariant()
    else k

/// "1.25×" — the speed as shown in the overlay and popup.
let formatSpeed (r: float) : string = emitJsExpr r "$0.toFixed(2) + '×'"

let displayKey (k: string) =
    match k with
    | " " -> "Space"
    | k when k.Length = 1 -> k.ToUpperInvariant()
    | k -> k

let defaultBindings =
    [| { Action = Slower; Key = "s"; Value = 0.1 }
       { Action = Faster; Key = "d"; Value = 0.1 }
       { Action = Reset; Key = "r"; Value = 1.0 }
       { Action = Rewind; Key = "z"; Value = 10.0 }
       { Action = Advance; Key = "x"; Value = 10.0 }
       { Action = Preferred; Key = "g"; Value = 1.8 }
       { Action = Display; Key = "v"; Value = 0.0 } |]

let defaults =
    { RememberSpeed = true
      ForceSpeed = false
      LiveSpeedControl = false
      AudioSupport = false
      StartHidden = false
      Opacity = 0.5
      Presets = [| 1.0; 1.25; 1.5; 1.75; 2.0; 2.5; 3.0 |]
      DisabledSites = [| "instagram.com"; "x.com"; "twitter.com"; "imgur.com"; "teams.microsoft.com"; "meet.google.com" |]
      AskWhichVideo = true
      Bindings = defaultBindings }

/// Value of the first binding for an action (used by overlay and popup buttons).
let valueFor (s: Settings) (action: Action) =
    s.Bindings
    |> Array.tryFind (fun b -> b.Action = action)
    |> Option.map (fun b -> b.Value)
    |> Option.defaultValue (Action.defaultValue action)

let isSiteDisabled (s: Settings) (hostname: string) =
    let host = hostname.ToLowerInvariant()

    s.DisabledSites
    |> Array.exists (fun d ->
        let d = d.Trim().ToLowerInvariant()
        d <> "" && (host = d || host.EndsWith("." + d)))

// ---- Serialisation -------------------------------------------------------
// Stored as plain JSON-like objects with explicit validation, so a corrupt or
// older stored value falls back to defaults field by field.

let private field (o: obj) (k: string) : obj = if isNull o then null else o?(k)

let private readBool o k d =
    match field o k with
    | :? bool as b -> b
    | _ -> d

let private readNum o k d =
    match field o k with
    | :? float as f when not (Double.IsNaN f) -> f
    | _ -> d

let private readStr o k =
    match field o k with
    | :? string as s -> Some s
    | _ -> None

let private readArr o k : obj[] option =
    let v = field o k
    if JS.Constructors.Array.isArray v then Some(unbox v) else None

let private bindingOfJs (b: obj) =
    match readStr b "action" |> Option.bind Action.ofId, readStr b "key" with
    | Some a, Some k when k <> "" ->
        Some
            { Action = a
              Key = normalizeKey k
              Value = readNum b "value" (Action.defaultValue a) }
    | _ -> None

let fromJs (o: obj) : Settings =
    let d = defaults

    { RememberSpeed = readBool o "rememberSpeed" d.RememberSpeed
      ForceSpeed = readBool o "forceSpeed" d.ForceSpeed
      LiveSpeedControl = readBool o "liveSpeedControl" d.LiveSpeedControl
      AudioSupport = readBool o "audioSupport" d.AudioSupport
      StartHidden = readBool o "startHidden" d.StartHidden
      Opacity = readNum o "opacity" d.Opacity |> max 0.1 |> min 1.0
      Presets =
        match readArr o "presets" with
        | Some xs ->
            xs
            |> Array.choose (function
                | :? float as f -> Some(clampSpeed f)
                | _ -> None)
        | None -> d.Presets
      DisabledSites =
        match readArr o "disabledSites" with
        | Some xs ->
            xs
            |> Array.choose (function
                | :? string as s -> Some s
                | _ -> None)
        | None -> d.DisabledSites
      AskWhichVideo = readBool o "askWhichVideo" d.AskWhichVideo
      Bindings =
        match readArr o "bindings" with
        | Some xs -> xs |> Array.choose bindingOfJs
        | None -> d.Bindings }

let toJs (s: Settings) : obj =
    // ResizeArray compiles to a plain JS Array (float[] would become a Float64Array).
    createObj
        [ "rememberSpeed" ==> s.RememberSpeed
          "forceSpeed" ==> s.ForceSpeed
          "liveSpeedControl" ==> s.LiveSpeedControl
          "audioSupport" ==> s.AudioSupport
          "startHidden" ==> s.StartHidden
          "opacity" ==> s.Opacity
          "presets" ==> ResizeArray(s.Presets)
          "disabledSites" ==> ResizeArray(s.DisabledSites)
          "askWhichVideo" ==> s.AskWhichVideo
          "bindings"
          ==> ResizeArray(
              s.Bindings
              |> Array.map (fun b ->
                  createObj [ "action" ==> Action.id b.Action; "key" ==> b.Key; "value" ==> b.Value ])
          ) ]

// ---- Storage --------------------------------------------------------------

let private settingsKey = "settings"
let private lastSpeedKey = "lastSpeed"

let load () : Async<Settings> =
    async {
        let! o = api.storage.local.get (box settingsKey) |> awaitPromise
        return fromJs (field o settingsKey)
    }

let save (s: Settings) : Async<unit> =
    api.storage.local.set (createObj [ settingsKey ==> toJs s ]) |> awaitPromise

let loadLastSpeed () : Async<float> =
    async {
        let! o = api.storage.local.get (box lastSpeedKey) |> awaitPromise
        return readNum o lastSpeedKey 1.0 |> clampSpeed
    }

let saveLastSpeed (r: float) : Async<unit> =
    api.storage.local.set (createObj [ lastSpeedKey ==> clampSpeed r ]) |> awaitPromise

let onSettingsChanged (f: Settings -> unit) =
    api.storage.onChanged.addListener (
        System.Action<obj, string>(fun changes area ->
            let c = field changes settingsKey
            if area = "local" && not (isNull c) then f (fromJs (field c "newValue")))
    )

let onLastSpeedChanged (f: float -> unit) =
    api.storage.onChanged.addListener (
        System.Action<obj, string>(fun changes area ->
            let c = field changes lastSpeedKey
            if area = "local" && not (isNull c) then f (readNum c "newValue" 1.0 |> clampSpeed))
    )
