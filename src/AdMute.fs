/// Mutes YouTube and Twitch ads while they play and unmutes when the content resumes.
///
/// Both sites play ads in their normal player and mark that state in the page: YouTube
/// adds `ad-showing` to its player, Twitch shows its "Ad" label. When those markers change,
/// only the selectors below need updating. Detection is by these player markers, not by
/// website address, so embedded YouTube/Twitch players on other sites are covered too.
module VideoHelper.AdMute

open Fable.Core
open Fable.Core.JsInterop
open Browser
open Browser.Types

type private Rule = { Name: string; AdShowing: string }

let private rules =
    [| { Name = "YouTube"
         AdShowing = ".html5-video-player.ad-showing, .html5-video-player.ad-interrupting" }
       { Name = "Twitch"
         AdShowing =
           "[data-a-target='video-ad-label'], [data-a-target='video-ad-countdown'], "
           + "[data-test-selector='ad-banner-default-text']" } |]

let private adSelector = rules |> Array.map (fun r -> r.AdShowing) |> String.concat ", "
let private badge = "AD · muted"

let mutable private enabled = true
let mutable private inAd = false
/// Videos we muted (unmuted again when the ad ends).
let private mutedByUs = ResizeArray<HTMLMediaElement>()
/// Videos that were already muted when the ad started (left muted afterwards).
let private mutedBefore = ResizeArray<HTMLMediaElement>()
let private videos = document.getElementsByTagName "video"

let private contains (list: ResizeArray<HTMLMediaElement>) (v: HTMLMediaElement) =
    list.Exists(fun x -> obj.ReferenceEquals(x, v))

let private allVideos () : HTMLMediaElement[] = Interop.arrayFrom videos

/// Keep every video muted for the whole ad: players re-apply their own volume when the
/// ad (or the next ad in a pod) loads, so this runs on every check, not just at the start.
let private enforce () =
    for v in allVideos () do
        if not v.muted then
            v.muted <- true
            if not (contains mutedByUs v) then mutedByUs.Add v

        SpeedController.setBadge v (Some badge)

let private adStarted () =
    inAd <- true
    mutedBefore.Clear()
    mutedByUs.Clear()

    for v in allVideos () do
        if v.muted then mutedBefore.Add v

    enforce ()

let private adEnded () =
    inAd <- false

    for v in mutedByUs do
        if not (contains mutedBefore v) then v.muted <- false

    for v in allVideos () do
        SpeedController.setBadge v None

    mutedByUs.Clear()
    mutedBefore.Clear()

let private check () =
    // Only frames with a video can be playing an ad; skip everything else cheaply.
    if enabled && videos.length > 0 then
        let adNow = not (isNull (document.querySelector adSelector))

        if adNow && not inAd then adStarted ()
        elif adNow then enforce ()
        elif inAd then adEnded ()
    elif inAd then
        adEnded ()

let updateSettings (muteAds: bool) =
    enabled <- muteAds
    check ()

let start (muteAds: bool) =
    enabled <- muteAds
    JS.setInterval check 400 |> ignore
