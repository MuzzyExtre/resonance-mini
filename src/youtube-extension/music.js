const rowSelector = [
  "ytmusic-responsive-list-item-renderer", "ytmusic-two-row-item-renderer"
].join(",");
const text = element => (element?.textContent || "").replace(/\s+/g, " ").trim();
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const player = () => document.querySelector("ytmusic-player-bar");
const songVideo = () => document.querySelector("video.html5-main-video, ytmusic-player video");

function signInLink() {
  return document.querySelector('ytmusic-nav-bar a[href^="https://accounts.google.com/ServiceLogin"]')?.href || "";
}

function signedIn() {
  return !signInLink() && !!document.querySelector("#avatar-btn, ytmusic-settings-button #avatar, ytmusic-settings-button yt-img-shadow img");
}

function asLink(anchor) {
  try {
    const url = new URL(anchor.getAttribute("href"), location.origin);
    if (url.origin !== location.origin) return null;
    if (url.pathname === "/watch" && /^[\w-]{11}$/.test(url.searchParams.get("v") || "")) {
      const playlist = location.pathname === "/playlist" && new URL(location.href).searchParams.get("list");
      if (playlist && !url.searchParams.has("list")) url.searchParams.set("list", playlist);
      return { kind: "song", url: url.href };
    }
    if (url.pathname === "/playlist" && /^[\w-]{2,100}$/.test(url.searchParams.get("list") || "")) {
      return { kind: "playlist", url: url.href };
    }
  } catch { }
  return null;
}

function readRows() {
  const results = [];
  const seen = new Set();
  for (const row of document.querySelectorAll(rowSelector)) {
    if (row.closest("[hidden]") || !row.closest("ytmusic-browse-response, ytmusic-search-page")) continue;
    const anchors = [...row.querySelectorAll("a[href]")];
    const title = row.querySelector(".title, .ytmusic-responsive-list-item-flex-column");
    const link = [title?.querySelector("a[href]"), ...anchors].filter(Boolean).map(anchor => ({ anchor, item: asLink(anchor) })).find(x => x.item);
    if (!link || seen.has(link.item.url)) continue;
    const name = text(link.anchor) || text(title) || link.anchor.getAttribute("aria-label");
    if (!name) continue;
    const meta = text(row.querySelector('.secondary-flex-columns a[href^="channel/"], .secondary-flex-columns a[href^="browse/UC"]')) ||
      text(row.querySelector(".secondary-flex-columns, #subtitle, .subtitle"));
    results.push({ ...link.item, title: name.slice(0, 250), artist: meta.slice(0, 300) });
    seen.add(link.item.url);
    if (results.length >= 500) break;
  }
  return results;
}

function state() {
  const bar = player();
  const video = songVideo();
  const data = navigator.mediaSession?.metadata;
  const title = data?.title || text(bar?.querySelector(".title"));
  if (!video || !title) return { signedIn: signedIn() };
  return {
    signedIn: signedIn(),
    title: title.slice(0, 250),
    artist: (data?.artist || text(bar?.querySelector(".byline"))).slice(0, 300),
    cover: data?.artwork?.at(-1)?.src || bar?.querySelector("img.image")?.src || "",
    playing: !video.paused && !video.ended,
    duration: Number.isFinite(video.duration) ? video.duration : 0,
    position: video.currentTime || 0,
    volume: video.muted ? 0 : video.volume,
    next: !!bar?.querySelector(".next-button:not([disabled])"),
    prev: !!bar?.querySelector(".previous-button:not([disabled])")
  };
}

async function start() {
  for (let i = 0; i < 12; i++) {
    const video = songVideo();
    if (video && !video.paused && video.readyState) return state();
    // Страница /watch обычно стартует сама. После загрузки нажимаем её штатную кнопку.
    const button = player()?.querySelector("#play-pause-button") ||
      document.querySelector("ytmusic-responsive-header-renderer ytmusic-play-button-renderer, ytmusic-detail-header-renderer ytmusic-play-button-renderer, ytmusic-responsive-header-renderer #play-button");
    if (button && ((i === 6 && location.pathname === "/watch") || (i === 2 && location.pathname === "/playlist")))
      button.click();
    await delay(350);
  }
  return { error: "start-in-browser" };
}

async function handle(request) {
  if (request.action === "status") return state();
  if (request.action === "signInLink")
    return { signedIn: signedIn(), signInLink: signInLink(), loading: !signInLink() && !signedIn() };
  if (request.action === "start") return start();
  if (request.action === "catalog") {
    if (!signedIn() && location.pathname !== "/search")
      return { url: location.href, signedIn: false, items: [], loading: !signInLink() };
    const ready = document.querySelector("ytmusic-section-list-renderer");
    if (!ready) return { loading: true };
    if (request.more) {
      const rows = [...ready.querySelectorAll(rowSelector)];
      rows.at(-1)?.scrollIntoView();
      await delay(1100);
    }
    return { url: location.href, signedIn: signedIn(), items: readRows() };
  }
  const video = songVideo();
  if (!video) return { error: "no-track" };
  switch (request.action) {
    case "play": await video.play(); break;
    case "pause": video.pause(); break;
    case "playpause": if (video.paused) await video.play(); else video.pause(); break;
    case "next": player()?.querySelector(".next-button")?.click(); break;
    case "prev": player()?.querySelector(".previous-button")?.click(); break;
    case "seek": if (Number.isFinite(request.value) && request.value >= 0) video.currentTime = request.value; break;
    case "volume":
      if (Number.isFinite(request.value) && request.value >= 0 && request.value <= 1) {
        video.volume = request.value;
        video.muted = false;
      }
      break;
    default: return { error: "invalid" };
  }
  return state();
}

chrome.runtime.onMessage.addListener((request, sender, reply) => {
  handle(request).then(result => reply({ url: location.href, ...result }), () => reply({ error: "start-in-browser", url: location.href }));
  return true;
});
chrome.runtime.sendMessage({ ready: true }).catch(() => {});
