/// All keyboard shortcuts, in one place. Runs on every page (including sites where the
/// speed controller is disabled), so the maximize shortcut always works.
module VideoHelper.Keys

open Browser
open Browser.Types
open VideoHelper.Settings

let mutable private settings = Settings.defaults
let mutable private maximize: unit -> unit = ignore
let mutable private relay: Action -> float -> unit = fun _ _ -> ()

let private modsOf (e: KeyboardEvent) =
    { Ctrl = e.ctrlKey
      Alt = e.altKey
      Shift = e.shiftKey
      Meta = e.metaKey }

let private matches (e: KeyboardEvent) (b: Binding) =
    let pressed = modsOf e

    if hasModifiers b.Mods then
        pressed = b.Mods && keyName true e.key e.code = b.Key
    else
        not (hasModifiers pressed) && keyName false e.key e.code = b.Key

let private consume (e: KeyboardEvent) =
    e.preventDefault ()
    e.stopPropagation ()

let private onKeyDown (e: KeyboardEvent) =
    if not (DomUtil.isEditableTarget e) then
        match settings.Bindings |> Array.tryFind (matches e) with
        | Some b when b.Action = Maximize ->
            maximize ()
            consume e
        | Some b ->
            if SpeedController.hasMedia () then
                // Keys we don't act on (speed keys on a live stream) go on to the page.
                if SpeedController.runAction b.Action b.Value then consume e
            elif DomUtil.hasChildFrames () then
                // The video may be in an iframe, which does not receive our key events.
                relay b.Action b.Value
        | None -> ()

let updateSettings (s: Settings) = settings <- s

let start (s: Settings) (onMaximize: unit -> unit) (onRelay: Action -> float -> unit) =
    settings <- s
    maximize <- onMaximize
    relay <- onRelay
    window.addEventListener ("keydown", (fun e -> onKeyDown (e :?> KeyboardEvent)), true)
