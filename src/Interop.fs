/// Minimal, hand-written bindings for the WebExtension APIs this extension uses.
/// Only what is declared here can be called, which keeps the surface easy to audit.
module VideoHelper.Interop

open Fable.Core
open Fable.Core.JsInterop

// Tab and frame IDs are JS numbers, not 32-bit ints: Firefox gives out-of-process iframes
// IDs above 2^32, and an F# `int` would silently truncate them (Fable emits `x | 0`).
type Tab =
    abstract id: float option
    abstract url: string option

type MessageSender =
    abstract tab: Tab option
    abstract frameId: float option

type ExtEvent<'Listener> =
    abstract addListener: listener: 'Listener -> unit

/// Message listener: (message, sender, sendResponse) -> true if sendResponse will be called later.
type MessageListener = System.Func<obj, MessageSender, (obj -> unit), bool>

type Runtime =
    abstract sendMessage: message: obj -> JS.Promise<obj>
    abstract onMessage: ExtEvent<MessageListener>
    abstract openOptionsPage: unit -> JS.Promise<unit>

type StorageArea =
    abstract get: keys: obj -> JS.Promise<obj>
    abstract set: items: obj -> JS.Promise<unit>

type Storage =
    abstract local: StorageArea
    /// (changes, areaName)
    abstract onChanged: ExtEvent<System.Action<obj, string>>

type Tabs =
    abstract query: queryInfo: obj -> JS.Promise<Tab[]>
    abstract sendMessage: tabId: float * message: obj * ?options: obj -> JS.Promise<obj>

type Command =
    abstract name: string option
    abstract shortcut: string option

type Commands =
    abstract onCommand: ExtEvent<System.Action<string>>
    abstract getAll: unit -> JS.Promise<Command[]>

type ExtensionApi =
    abstract runtime: Runtime
    abstract storage: Storage
    abstract tabs: Tabs
    abstract commands: Commands

/// `browser` on Firefox, `chrome` on Chromium. Both return promises under Manifest V3.
/// The `runtime.id` check guards against a page element with id="browser" shadowing the global.
let api: ExtensionApi =
    emitJsExpr () "(globalThis.browser?.runtime?.id ? globalThis.browser : globalThis.chrome)"

let awaitPromise (p: JS.Promise<'T>) : Async<'T> = Async.AwaitPromise p

/// Run a promise for its side effect and swallow rejections (e.g. "no receiving end").
let fireAndForget (p: JS.Promise<'T>) : unit = emitJsStatement p "$0.catch(() => {})"

/// Start an async computation, logging (not throwing) any error.
let startSafe (work: Async<unit>) : unit =
    Async.StartImmediate(
        async {
            try
                do! work
            with ex ->
                JS.console.warn ("[Video Helper]", ex.Message)
        }
    )

// Small JS built-ins that are not in the Fable DOM bindings.

type WeakSet<'T> =
    abstract has: 'T -> bool
    abstract add: 'T -> unit

[<Emit("new WeakSet()")>]
let newWeakSet<'T> () : WeakSet<'T> = jsNative

[<Emit("Array.from($0)")>]
let arrayFrom<'T> (arrayLike: obj) : 'T[] = jsNative

[<Emit("new MutationObserver($0)")>]
let newMutationObserver (callback: System.Action<obj[], obj>) : obj = jsNative

[<Emit("new ResizeObserver($0)")>]
let newResizeObserver (callback: System.Action<obj[], obj>) : obj = jsNative

[<Emit("crypto.randomUUID()")>]
let randomId () : string = jsNative
