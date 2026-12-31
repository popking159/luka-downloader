const api = typeof browser !== "undefined" ? browser : chrome;

const DEFAULT_SETTINGS = {
  enabled: true,
  port: 9654,
  token: "",
  minSizeBytes: 512 * 1024,
  interceptMagnets: true,
  showVideoButton: true,
  excludedDomains: [],
  interceptExtensions: [
    ".zip", ".rar", ".7z", ".tar", ".gz", ".iso",
    ".exe", ".msi", ".apk", ".dmg",
    ".mp4", ".mkv", ".avi", ".mov", ".webm", ".m3u8",
    ".mp3", ".m4a", ".flac", ".wav", ".ogg",
    ".pdf", ".docx", ".xlsx", ".pptx", ".epub",
    ".torrent"
  ]
};

const detectedMediaByTab = new Map();

async function loadBundledConfig() {
  try {
    const url = api.runtime.getURL("bridge-config.json");
    const resp = await fetch(url, { cache: "no-store" });
    if (!resp.ok) return null;
    const cfg = await resp.json();
    if (cfg && typeof cfg.token === "string" && cfg.token.trim().length > 0) {
      return {
        port: typeof cfg.port === "number" && cfg.port >= 1024 && cfg.port <= 65535 ? cfg.port : 9654,
        token: cfg.token.trim(),
        interceptExtensions: Array.isArray(cfg.interceptExtensions)
          ? cfg.interceptExtensions.map((e) => String(e).trim().toLowerCase()).filter(Boolean)
          : null
      };
    }
  } catch {
    // No bundled bridge-config.json yet
  }
  return null;
}

async function applyBundledConfigIfNeeded(forceIfChanged = false) {
  const bundled = await loadBundledConfig();
  if (!bundled) return null;
  const current = await new Promise((resolve) => {
    api.storage.local.get({ port: 9654, token: "", interceptExtensions: DEFAULT_SETTINGS.interceptExtensions }, resolve);
  });

  const patch = {};
  if (!current.token || (forceIfChanged && (current.token !== bundled.token || current.port !== bundled.port))) {
    patch.port = bundled.port;
    patch.token = bundled.token;
  }

  if (bundled.interceptExtensions && bundled.interceptExtensions.length > 0) {
    const existing = Array.isArray(current.interceptExtensions) ? current.interceptExtensions : [];
    const merged = Array.from(new Set([...existing.map((e) => e.toLowerCase()), ...bundled.interceptExtensions]));
    if (merged.length !== existing.length) {
      patch.interceptExtensions = merged;
    }
  }

  if (Object.keys(patch).length > 0) {
    await new Promise((resolve) => api.storage.local.set(patch, resolve));
    return { ...current, ...patch };
  }
  return null;
}

async function getSettings() {
  const res = await new Promise((resolve) => {
    api.storage.local.get(DEFAULT_SETTINGS, (r) => resolve({ ...DEFAULT_SETTINGS, ...r }));
  });
  if (!res.token) {
    const bundled = await applyBundledConfigIfNeeded(true);
    if (bundled) {
      res.port = bundled.port;
      res.token = bundled.token;
    }
  }
  return res;
}

function getHostname(url) {
  try {
    return new URL(url).hostname.toLowerCase();
  } catch {
    return "";
  }
}

function isDomainExcluded(url, excludedList) {
  const host = getHostname(url);
  if (!host) return false;
  return (excludedList || []).some((d) => {
    const clean = d.trim().toLowerCase();
    return clean && (host === clean || host.endsWith("." + clean));
  });
}

function matchesExtension(url, extList) {
  try {
    const pathname = new URL(url).pathname.toLowerCase();
    return (extList || []).some((ext) => pathname.endsWith(ext.trim().toLowerCase()));
  } catch {
    return false;
  }
}

async function getCookiesHeader(url) {
  return new Promise((resolve) => {
    if (!api.cookies || !api.cookies.getAll) return resolve("");
    api.cookies.getAll({ url }, (cookies) => {
      if (!cookies || !cookies.length) return resolve("");
      resolve(cookies.map((c) => `${c.name}=${c.value}`).join("; "));
    });
  });
}

async function bridgeFetch(path, method = "GET", body = null) {
  const settings = await getSettings();
  const baseUrl = `http://127.0.0.1:${settings.port}`;
  const headers = { "Content-Type": "application/json" };
  if (settings.token) headers["X-Luka-Token"] = settings.token;

  const opts = { method, headers };
  if (body !== null) opts.body = JSON.stringify(body);
  return fetch(`${baseUrl}${path}`, opts);
}

async function checkHealth() {
  try {
    const resp = await bridgeFetch("/health", "GET");
    if (!resp.ok) return { online: false };
    const data = await resp.json();
    let activeCount = 0;
    try {
      const statusResp = await bridgeFetch("/api/status", "GET");
      if (statusResp.ok) {
        const st = await statusResp.json();
        activeCount = st.activeCount || 0;
      }
    } catch { /* token may need refresh */ }
    return { online: true, app: data.app, version: data.version, activeCount };
  } catch {
    return { online: false };
  }
}

function isTorrentUrl(url, fileName = "") {
  if (!url) return false;
  if (/^magnet:/i.test(url.trim())) return true;
  if (matchesExtension(url, [".torrent"])) return true;
  if (fileName && fileName.toLowerCase().endsWith(".torrent")) return true;
  return false;
}

async function sendDownload(url, fileName = "", referer = "", isMedia = false) {
  const cookies = /^https?:/i.test(url) ? await getCookiesHeader(url) : "";
  const endpoint = isMedia ? "/api/media" : "/api/download";
  const resp = await bridgeFetch(endpoint, "POST", {
    url,
    fileName,
    referer,
    cookies,
    userAgent: navigator.userAgent,
    autoStart: true
  });
  return resp.ok;
}

async function sendTorrent(url, fileName = "", referer = "") {
  const cookies = /^https?:/i.test(url) ? await getCookiesHeader(url) : "";
  const resp = await bridgeFetch("/api/torrent", "POST", {
    url,
    fileName,
    referer,
    cookies,
    userAgent: navigator.userAgent,
    autoStart: true,
    openDialog: true
  });
  return resp.ok;
}

// Intercept browser downloads
api.downloads.onCreated.addListener(async (item) => {
  try {
    const settings = await getSettings();
    if (!settings.enabled || !settings.token) return;
    if (!item.url || (!item.url.startsWith("http://") && !item.url.startsWith("https://"))) return;
    if (isDomainExcluded(item.url, settings.excludedDomains)) return;
    if (item.referrer && isDomainExcluded(item.referrer, settings.excludedDomains)) return;

    const isTorrent = isTorrentUrl(item.url, item.filename || "");
    const extOk = isTorrent ||
                  matchesExtension(item.url, settings.interceptExtensions) ||
                  (item.filename && matchesExtension("http://local/" + item.filename, settings.interceptExtensions));
    const sizeOk = item.fileSize > 0 && item.fileSize >= settings.minSizeBytes;
    if (!extOk && !sizeOk) return;

    const sent = isTorrent
      ? await sendTorrent(item.url, item.filename || "", item.referrer || "")
      : await sendDownload(item.url, item.filename || "", item.referrer || "", false);
    if (sent) {
      api.downloads.cancel(item.id, () => {
        if (api.downloads.erase) api.downloads.erase({ id: item.id });
      });
    }
  } catch {
    // Gracefully fall back to browser download when desktop app is offline
  }
});

// Sniff video/audio/HLS streams per tab
const MEDIA_EXT_RE = /\.(m3u8|mp4|webm|mpd|mkv|mp3|m4a|opus|flac)(\?|$)/i;
if (api.webRequest && api.webRequest.onHeadersReceived) {
  api.webRequest.onHeadersReceived.addListener(
    (details) => {
      if (details.tabId < 0) return;
      const url = details.url;
      let isMedia = MEDIA_EXT_RE.test(url);
      let contentType = "";
      if (details.responseHeaders) {
        const ct = details.responseHeaders.find((h) => h.name.toLowerCase() === "content-type");
        if (ct && ct.value) {
          contentType = ct.value.toLowerCase();
          if (contentType.includes("mpegurl") || contentType.startsWith("video/") || contentType.startsWith("audio/")) {
            isMedia = true;
          }
        }
      }
      if (!isMedia) return;

      if (!detectedMediaByTab.has(details.tabId)) {
        detectedMediaByTab.set(details.tabId, []);
      }
      const list = detectedMediaByTab.get(details.tabId);
      if (!list.some((m) => m.url === url)) {
        list.unshift({ url, contentType, ts: Date.now() });
        if (list.length > 30) list.pop();
      }
    },
    { urls: ["http://*/*", "https://*/*"] },
    ["responseHeaders"]
  );
}

api.tabs.onRemoved.addListener((tabId) => {
  detectedMediaByTab.delete(tabId);
});

// Context menus & automatic pairing on install/startup
function setupMenus() {
  api.contextMenus.removeAll(() => {
    api.contextMenus.create({
      id: "luka-download-link",
      title: "Download with Luka Downloader",
      contexts: ["link", "video", "audio", "image"]
    });
    api.contextMenus.create({
      id: "luka-grab-page",
      title: "Grab all links on page with Luka",
      contexts: ["page"]
    });
  });
}

async function autoPairAndPing() {
  await applyBundledConfigIfNeeded(true);
  await checkHealth();
}

api.runtime.onInstalled.addListener(() => {
  setupMenus();
  autoPairAndPing();
});
if (api.runtime.onStartup) {
  api.runtime.onStartup.addListener(() => {
    setupMenus();
    autoPairAndPing();
  });
}
// Also attempt auto-pair immediately when service worker wakes up
autoPairAndPing();

api.contextMenus.onClicked.addListener(async (info, tab) => {
  if (info.menuItemId === "luka-download-link") {
    const url = info.linkUrl || info.srcUrl;
    if (!url) return;
    if (isTorrentUrl(url)) {
      await sendTorrent(url, "", tab?.url || "");
    } else {
      await sendDownload(url, "", tab?.url || "", false);
    }
  } else if (info.menuItemId === "luka-grab-page" && tab?.url) {
    await bridgeFetch("/api/grab", "POST", { pageUrl: tab.url });
  }
});

// Messaging from popup, options, and content scripts
api.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  (async () => {
    if (msg.type === "GET_HEALTH") {
      sendResponse(await checkHealth());
    } else if (msg.type === "GET_TAB_MEDIA") {
      const list = detectedMediaByTab.get(msg.tabId) || [];
      sendResponse({ media: list });
    } else if (msg.type === "SEND_TORRENT") {
      const ok = await sendTorrent(msg.url, msg.fileName || "", msg.referer || sender?.tab?.url || "");
      sendResponse({ ok });
    } else if (msg.type === "SEND_DOWNLOAD") {
      const ok = await sendDownload(msg.url, msg.fileName || "", msg.referer || sender?.tab?.url || "", !!msg.isMedia);
      sendResponse({ ok });
    } else if (msg.type === "GRAB_PAGE") {
      const resp = await bridgeFetch("/api/grab", "POST", { pageUrl: msg.pageUrl });
      sendResponse({ ok: resp.ok });
    } else if (msg.type === "TEST_CONNECTION") {
      sendResponse(await checkHealth());
    }
  })().catch(() => sendResponse({ ok: false, online: false }));
  return true;
});
