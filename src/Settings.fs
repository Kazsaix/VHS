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
    | Maximize

module Action =
    let all = [| Slower; Faster; Reset; Preferred; Rewind; Advance; Display; Pause; Mute; Maximize |]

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
        | Maximize -> "maximize"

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
        | Maximize -> "Maximize / restore video"

    let hasValue =
        function
        | Display
        | Pause
        | Mute
        | Maximize -> false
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
        | Mute
        | Maximize -> 0.0

/// Modifier keys of a shortcut. Plain shortcuts (none of Ctrl/Alt/Meta) match on the
/// character typed, with or without Shift; shortcuts with modifiers match exactly.
type Modifiers =
    { Ctrl: bool
      Alt: bool
      Shift: bool
      Meta: bool }

let noMods =
    { Ctrl = false
      Alt = false
      Shift = false
      Meta = false }

type Binding =
    { Action: Action
      Key: string
      Value: float
      Mods: Modifiers }

let hasModifiers (m: Modifiers) = m.Ctrl || m.Alt || m.Meta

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
        /// Speeds that clicking the overlay's speed label steps through (empty: clicking does nothing).
        CycleSpeeds: float[]
        /// Hostnames where the speed controller is disabled (subdomains included).
        DisabledSites: string[]
        /// When a page has several videos, let the user pick which one to maximize.
        AskWhichVideo: bool
        /// Mute YouTube and Twitch ads while they play.
        MuteAds: bool
        /// All keyboard shortcuts, including maximize.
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

/// Key name stored for a key press. Plain shortcuts use the character typed. Shortcuts with
/// Ctrl/Alt/Meta use the physical letter/digit key (`code`), since e.g. Alt+M types "µ" on macOS.
let keyName (withModifiers: bool) (key: string) (code: string) =
    if withModifiers && not (isNull code) && code.StartsWith "Key" && code.Length = 4 then
        code.Substring(3).ToLowerInvariant()
    elif withModifiers && not (isNull code) && code.StartsWith "Digit" && code.Length = 6 then
        code.Substring 5
    else
        normalizeKey key

/// "Alt+Shift+M"
let displayBinding (key: string) (m: Modifiers) =
    (if m.Ctrl then "Ctrl+" else "")
    + (if m.Alt then "Alt+" else "")
    + (if m.Shift && hasModifiers m then "Shift+" else "")
    + (if m.Meta then "Meta+" else "")
    + displayKey key

let private bind action key value =
    { Action = action
      Key = key
      Value = value
      Mods = noMods }

let defaultMaximizeBinding =
    { bind Maximize "m" 0.0 with
        Mods = { noMods with Alt = true; Shift = true } }

let defaultBindings =
    [| bind Slower "s" 0.1
       bind Faster "d" 0.1
       bind Reset "r" 1.0
       bind Rewind "z" 10.0
       bind Advance "x" 10.0
       bind Preferred "g" 1.8
       bind Display "v" 0.0
       defaultMaximizeBinding |]

let defaults =
    { RememberSpeed = true
      ForceSpeed = false
      LiveSpeedControl = false
      AudioSupport = false
      StartHidden = false
      Opacity = 0.5
      Presets = [| 1.0; 1.25; 1.5; 1.75; 2.0; 2.5; 3.0 |]
      CycleSpeeds = [| 0.5; 1.0; 2.0; 3.0 |]
      DisabledSites = [| "instagram.com"; "x.com"; "twitter.com"; "imgur.com"; "teams.microsoft.com"; "meet.google.com" |]
      AskWhichVideo = true
      MuteAds = true
      Bindings = defaultBindings }

/// Value of the first binding for an action (used by overlay and popup buttons).
/// The speed after `current` when clicking the speed label: the next one in the list if
/// `current` is in it (wrapping round), otherwise the lowest listed speed above `current`,
/// or the first one if there is none.
let nextCycleSpeed (speeds: float[]) (current: float) : float option =
    if speeds.Length = 0 then
        None
    else
        match speeds |> Array.tryFindIndex (fun r -> abs (r - current) < 0.001) with
        | Some i -> Some speeds.[(i + 1) % speeds.Length]
        | None ->
            let above = speeds |> Array.filter (fun r -> r > current)
            Some(if above.Length > 0 then Array.min above else speeds.[0])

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
              Value = readNum b "value" (Action.defaultValue a)
              Mods =
                { Ctrl = readBool b "ctrl" false
                  Alt = readBool b "alt" false
                  Shift = readBool b "shift" false
                  Meta = readBool b "meta" false } }
    | _ -> None

/// Stored settings format. Version 2 moved the maximize shortcut from the browser's own
/// shortcut settings into ours: older saved shortcut lists get the default one added.
let private formatVersion = 2.0

let private readSpeeds o k (d: float[]) =
    match readArr o k with
    | Some xs ->
        xs
        |> Array.choose (function
            | :? float as f when not (Double.IsNaN f) -> Some(clampSpeed f)
            | _ -> None)
    | None -> d

let fromJs (o: obj) : Settings =
    let d = defaults

    { RememberSpeed = readBool o "rememberSpeed" d.RememberSpeed
      ForceSpeed = readBool o "forceSpeed" d.ForceSpeed
      LiveSpeedControl = readBool o "liveSpeedControl" d.LiveSpeedControl
      AudioSupport = readBool o "audioSupport" d.AudioSupport
      StartHidden = readBool o "startHidden" d.StartHidden
      Opacity = readNum o "opacity" d.Opacity |> max 0.1 |> min 1.0
      Presets = readSpeeds o "presets" d.Presets
      CycleSpeeds = readSpeeds o "cycleSpeeds" d.CycleSpeeds
      DisabledSites =
        match readArr o "disabledSites" with
        | Some xs ->
            xs
            |> Array.choose (function
                | :? string as s -> Some s
                | _ -> None)
        | None -> d.DisabledSites
      AskWhichVideo = readBool o "askWhichVideo" d.AskWhichVideo
      MuteAds = readBool o "muteAds" d.MuteAds
      Bindings =
        match readArr o "bindings" with
        | Some xs ->
            let saved = xs |> Array.choose bindingOfJs

            if readNum o "version" 1.0 < 2.0 && not (saved |> Array.exists (fun b -> b.Action = Maximize)) then
                Array.append saved [| defaultMaximizeBinding |]
            else
                saved
        | None -> d.Bindings }

let toJs (s: Settings) : obj =
    // ResizeArray compiles to a plain JS Array (float[] would become a Float64Array).
    createObj
        [ "version" ==> formatVersion
          "rememberSpeed" ==> s.RememberSpeed
          "forceSpeed" ==> s.ForceSpeed
          "liveSpeedControl" ==> s.LiveSpeedControl
          "audioSupport" ==> s.AudioSupport
          "startHidden" ==> s.StartHidden
          "opacity" ==> s.Opacity
          "presets" ==> ResizeArray(s.Presets)
          "cycleSpeeds" ==> ResizeArray(s.CycleSpeeds)
          "disabledSites" ==> ResizeArray(s.DisabledSites)
          "askWhichVideo" ==> s.AskWhichVideo
          "muteAds" ==> s.MuteAds
          "bindings"
          ==> ResizeArray(
              s.Bindings
              |> Array.map (fun b ->
                  createObj
                      [ "action" ==> Action.id b.Action
                        "key" ==> b.Key
                        "value" ==> b.Value
                        "ctrl" ==> b.Mods.Ctrl
                        "alt" ==> b.Mods.Alt
                        "shift" ==> b.Mods.Shift
                        "meta" ==> b.Mods.Meta ])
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
