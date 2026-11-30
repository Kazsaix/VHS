/// Live-stream detection. Speed control is off for live streams by default: speeding up
/// a live stream just runs into the live edge and stalls, and players (hls.js, YouTube,
/// Twitch…) adjust the rate themselves to stay near the edge.
module VideoHelper.Live

open System
open Fable.Core.JsInterop
open Browser.Types

/// Classes/attributes player libraries put on their container when playing a live stream.
let private playerHints =
    String.Join(
        ", ",
        [| ".jw-flag-live" // JW Player
           ".vjs-live" // Video.js
           ".ytp-live" // YouTube
           "media-controller[mediastreamtype='live']" // media-chrome
           "[data-a-player-state='live']" // Twitch
           ".shaka-live" // Shaka (custom UIs)
           // Site wrappers around a player, e.g. NBC's ".player--live" / ".is-livestream"
           // (JW Player via hls.js there reports a finite, slowly growing duration).
           "[class*='livestream' i]"
           "[class*='live-stream' i]"
           "[class*='player--live' i]"
           ".is-live" |]
    )

/// Per-media tracking for the "duration keeps growing" signal.
type Tracker =
    { mutable LastDuration: float
      mutable Growths: int
      mutable LastGrowthAt: float }

let newTracker () =
    { LastDuration = nan
      Growths = 0
      LastGrowthAt = 0.0 }

/// hls.js (by default) and some other players report a finite duration for live streams
/// that grows as new segments arrive, seconds apart. A video-on-demand duration is set once
/// (or grows in a quick burst while one chunk of data is parsed, as in Firefox), so only
/// increases at least a second apart count, and three of them mark the stream as live.
let onDurationChange (t: Tracker) (m: HTMLMediaElement) =
    let d = m.duration

    if not (Double.IsNaN d || Double.IsInfinity d) then
        let now = Fable.Core.JS.Constructors.Date.now ()

        if not (Double.IsNaN t.LastDuration) && d > t.LastDuration + 0.5 && now - t.LastGrowthAt >= 1000.0 then
            t.Growths <- t.Growths + 1
            t.LastGrowthAt <- now

        t.LastDuration <- d

/// New source loaded into the element: forget what we learned about the previous one.
let reset (t: Tracker) =
    t.LastDuration <- nan
    t.Growths <- 0
    t.LastGrowthAt <- 0.0

let isLive (t: Tracker) (m: HTMLMediaElement) =
    Double.IsPositiveInfinity m.duration // native HLS, dash.js, Shaka, Twitch/IVS, hls.js liveDurationInfinity
    || t.Growths >= 3
    || not (isNull (m?closest (playerHints)))
