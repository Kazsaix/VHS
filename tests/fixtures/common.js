// Shared helpers for fixture pages. Each page calls `register({ video, player, controls })`
// with functions returning its elements; the test suite reads them through window.fixture.
// Keys that reach the page (the extension stops the ones it handles).
window.keysSeen = [];
addEventListener("keydown", (e) => keysSeen.push(e.key));

window.register = (fx) => {
  window.fixture = fx;
  const wait = () => {
    const v = fx.video();
    if (!v) return setTimeout(wait, 100);
    v.muted = true;
    const done = () => (window.fixtureReady = true);
    if (!v.paused && v.readyState >= 2) done();
    else {
      v.addEventListener("playing", done, { once: true });
      v.play?.().catch(() => {});
    }
  };
  wait();
};
