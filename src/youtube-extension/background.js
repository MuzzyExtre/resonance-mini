const root = new URL("https://music.youtube.com/");
const host = "com.resonance.mini.music";
let port;
let playbackTab;
let catalogTab;

function musicUrl(value) {
  try {
    const url = new URL(value);
    return url.origin === root.origin && !url.username && !url.password ? url : null;
  } catch {
    return null;
  }
}

async function currentTab(id) {
  if (id == null) return null;
  try {
    return await chrome.tabs.get(id);
  } catch {
    return null;
  }
}

async function playerUrl(url, active) {
  let tab = await currentTab(playbackTab);
  if (!tab) {
    tab = await chrome.tabs.create({ url: url.href, active });
    playbackTab = tab.id;
    return tab.id;
  }
  if (tab.url !== url.href || active) {
    await chrome.tabs.update(tab.id, tab.url === url.href ? { active } : { url: url.href, active });
  }
  if (active) await chrome.windows.update(tab.windowId, { focused: true });
  return tab.id;
}

async function tabMessage(id, message, expectedUrl) {
  for (let attempt = 0; attempt < 30; attempt++) {
    try {
      const result = await chrome.tabs.sendMessage(id, message);
      if (result && (!expectedUrl || samePage(result.url, expectedUrl)) && !result.loading) return result;
    } catch {
      // Первая загрузка страницы ещё не завершилась.
    }
    await new Promise(resolve => setTimeout(resolve, 300));
  }
  return { error: "youtube-unavailable" };
}

function samePage(actual, expected) {
  const page = musicUrl(actual);
  const target = musicUrl(expected);
  if (!page || !target || page.pathname !== target.pathname) return false;
  return ["v", "list", "q"].every(key => page.searchParams.get(key) === target.searchParams.get(key));
}

async function catalog(request) {
  const url = musicUrl(request.url);
  if (!url || (!["/library/songs", "/library/playlists", "/playlist", "/search"].includes(url.pathname) &&
      !url.pathname.startsWith("/browse/"))) {
    return { error: "invalid" };
  }
  const tab = await currentTab(catalogTab);
  if (!tab) catalogTab = (await chrome.tabs.create({ url: url.href, active: false })).id;
  else if (tab.url !== url.href) await chrome.tabs.update(tab.id, { url: url.href });
  return tabMessage(catalogTab, { action: "catalog", more: request.more === true }, url.href);
}

async function dispatch(request) {
  if (request.action === "catalog") return catalog(request);
  if (request.action === "focus") {
    const tab = await currentTab(playbackTab);
    if (tab && musicUrl(tab.url)) await playerUrl(new URL(tab.url), true);
    return {};
  }
  if (request.action === "signin") {
    const id = await playerUrl(root, true);
    const page = await tabMessage(id, { action: "signInLink" }, root.href);
    if (!page.signInLink) return page.signedIn ? {} : { error: "youtube-unavailable" };
    const login = new URL(page.signInLink);
    if (login.origin !== "https://accounts.google.com" || login.pathname !== "/ServiceLogin") return { error: "invalid" };
    await playerUrl(login, true);
    return {};
  }
  if (request.action === "play" || request.action === "show") {
    const url = musicUrl(request.url);
    if (!url) return { error: "invalid" };
    const id = await playerUrl(url, request.action === "show");
    if (request.action === "show") return {};
    return tabMessage(id, { action: "start" }, url.href);
  }
  const tab = await currentTab(playbackTab);
  if (!tab || !musicUrl(tab.url)) return { signedIn: false };
  return await chrome.tabs.sendMessage(tab.id, request);
}

function connect(tab) {
  if (tab && musicUrl(tab.url) && tab.id !== catalogTab) playbackTab = tab.id;
  if (port) return;
  const connection = chrome.runtime.connectNative(host);
  port = connection;
  connection.onMessage.addListener(async request => {
    let result;
    try {
      result = await dispatch(request);
    } catch {
      result = { error: "youtube-unavailable" };
    }
    if (port === connection) connection.postMessage(result);
  });
  connection.onDisconnect.addListener(() => {
    if (port === connection) port = null;
    chrome.action.setBadgeText({ text: "" });
    void chrome.runtime.lastError;
  });
  chrome.action.setBadgeText({ text: "✓" });
}

chrome.action.onClicked.addListener(async tab => {
  connect(tab);
  if (!await currentTab(playbackTab)) await playerUrl(root, true);
});
chrome.runtime.onInstalled.addListener(async () => {
  const tabs = await chrome.tabs.query({ url: root.href + "*" });
  connect(tabs[0]);
});
chrome.runtime.onMessage.addListener((message, sender) => {
  if (message.ready && sender.tab && sender.tab.id !== catalogTab) {
    if (playbackTab == null || playbackTab === sender.tab.id) connect(sender.tab);
  }
});
