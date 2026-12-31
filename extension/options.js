const api = typeof browser !== "undefined" ? browser : chrome;

const DEFAULTS = {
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

async function loadBundledConfig() {
  try {
    const url = api.runtime.getURL("bridge-config.json");
    const resp = await fetch(url, { cache: "no-store" });
    if (!resp.ok) return null;
    const cfg = await resp.json();
    if (cfg && typeof cfg.token === "string" && cfg.token.trim().length > 0) {
      return {
        port: cfg.port || 9654,
        token: cfg.token.trim(),
        interceptExtensions: Array.isArray(cfg.interceptExtensions) ? cfg.interceptExtensions : null
      };
    }
  } catch { /* ignore */ }
  return null;
}

document.addEventListener("DOMContentLoaded", () => {
  const portEl = document.getElementById("port");
  const tokenEl = document.getElementById("token");
  const minSizeEl = document.getElementById("minSize");
  const extEl = document.getElementById("extensions");
  const exclEl = document.getElementById("excluded");
  const enabledEl = document.getElementById("enabled");
  const interceptMagnetsEl = document.getElementById("interceptMagnets");
  const videoBtnEl = document.getElementById("videoBtn");
  const statusEl = document.getElementById("status");

  api.storage.local.get(DEFAULTS, async (res) => {
    let port = res.port;
    let token = res.token;
    let exts = Array.isArray(res.interceptExtensions) ? res.interceptExtensions : [];
    const bundled = await loadBundledConfig();
    if (bundled) {
      if (!token) {
        port = bundled.port;
        token = bundled.token;
        api.storage.local.set({ port, token });
        statusEl.textContent = "Auto-paired with Luka Downloader desktop app ✓";
      }
      if (bundled.interceptExtensions && bundled.interceptExtensions.length > 0) {
        exts = Array.from(new Set([...exts.map((e) => e.toLowerCase()), ...bundled.interceptExtensions.map((e) => e.toLowerCase())]));
      }
    }
    portEl.value = port;
    tokenEl.value = token;
    minSizeEl.value = Math.round((res.minSizeBytes || 0) / 1024);
    extEl.value = exts.join(", ");
    exclEl.value = (res.excludedDomains || []).join("\n");
    enabledEl.checked = res.enabled !== false;
    interceptMagnetsEl.checked = res.interceptMagnets !== false;
    videoBtnEl.checked = res.showVideoButton !== false;
  });

  document.getElementById("saveBtn").addEventListener("click", () => {
    const data = {
      port: Math.max(1024, Math.min(65535, parseInt(portEl.value, 10) || 9654)),
      token: tokenEl.value.trim(),
      minSizeBytes: Math.max(0, parseInt(minSizeEl.value, 10) || 0) * 1024,
      interceptExtensions: extEl.value.split(",").map((s) => s.trim().toLowerCase()).filter(Boolean),
      excludedDomains: exclEl.value.split(/\r?\n/).map((s) => s.trim().toLowerCase()).filter(Boolean),
      enabled: enabledEl.checked,
      interceptMagnets: interceptMagnetsEl.checked,
      showVideoButton: videoBtnEl.checked
    };
    api.storage.local.set(data, () => {
      statusEl.textContent = "Options saved!";
    });
  });

  document.getElementById("testBtn").addEventListener("click", () => {
    statusEl.textContent = "Testing connection...";
    api.runtime.sendMessage({ type: "TEST_CONNECTION" }, (res) => {
      if (res && res.online) {
        statusEl.textContent = `Connected to ${res.app} v${res.version} (Active downloads: ${res.activeCount || 0}).`;
      } else {
        statusEl.textContent = "Could not connect. Make sure Luka Downloader is running and the port/token match.";
      }
    });
  });
});
