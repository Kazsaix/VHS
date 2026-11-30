module VideoHelper.DomUtil

open Fable.Core.JsInterop
open Browser
open Browser.Types

/// The element's shadow root, if it is open (closed roots are not reachable).
let openShadowRoot (el: Element) : Node option =
    let sr: Node = el?shadowRoot
    if isNull sr then None else Some sr

/// Visit `root` (if it is an element) and every element below it, descending into
/// open shadow roots. `onShadowRoot` is called for each shadow root found.
let rec walkElements (root: Node) (visit: Element -> unit) (onShadowRoot: Node -> unit) =
    let handle (el: Element) =
        visit el

        match openShadowRoot el with
        | Some sr ->
            onShadowRoot sr
            walkElements sr visit onShadowRoot
        | None -> ()

    if root.nodeType = 1.0 then handle (unbox root)
    let walker: obj = document?createTreeWalker (root, 1) // NodeFilter.SHOW_ELEMENT
    let mutable n: obj = walker?nextNode ()

    while not (isNull n) do
        handle (unbox n)
        n <- walker?nextNode ()

let allElements (root: Node) (predicate: Element -> bool) : Element[] =
    let found = ResizeArray()
    walkElements root (fun el -> if predicate el then found.Add el) ignore
    found.ToArray()

/// Parent element, stepping out of a shadow root to its host.
let parentAcrossShadow (el: Element) : Element option =
    let p = el.parentNode

    if isNull p then None
    elif p.nodeType = 1.0 then Some(unbox p)
    elif p.nodeType = 11.0 && not (isNull p?host) then Some(unbox p?host)
    else None

let private nonTextInputTypes =
    [| "button"; "checkbox"; "radio"; "range"; "submit"; "reset"; "image"; "color"; "file" |]

/// True when a key event is aimed at something the user is typing into.
let isEditableTarget (e: Event) =
    let path: obj[] = e?composedPath ()
    let t: obj = if path.Length > 0 then path.[0] else box e.target

    if isNull t then
        false
    else
        match (t?tagName: string) with
        | "INPUT" -> not (Array.contains (string t?``type``) nonTextInputTypes)
        | "TEXTAREA"
        | "SELECT" -> true
        | _ -> (t?isContentEditable: bool) = true

let hasChildFrames () = not (isNull (document.querySelector "iframe, frame"))

let isTopFrame () = obj.ReferenceEquals(window.top, window.self)

let rect (el: Element) = el.getBoundingClientRect ()

let dispatchResize () =
    window.dispatchEvent (Event.Create "resize") |> ignore
