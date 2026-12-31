const api = typeof browser !== "undefined" ? browser : chrome;

const DEFAULTS = {
  enabled: true,
  port: 9654,
  token: "",
  minSizeBytes: 512 * 1024,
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

document.addEventListener("DOMContentLoaded", () => {
  const portEl = document.getElementById("port");
  const tokenEl = document.getElementById("token");
  const minSizeEl = document.getElementById("minSize");
  const extEl = document.getElementById("extensions");
  const exclEl = document.getElementById("excluded");
  const enabledEl = document.getElementById("enabled");
  const videoBtnEl = document.getElementById("videoBtn");
  const statusEl = document.getElementById("status");

  api.storage.local.get(DEFAULTS, (res) => {
    portEl.value = res.port;
    tokenEl.value = res.token;
    minSizeEl.value = Math.round((res.minSizeBytes || 0) / 1024);
    extEl.value = (res.interceptExtensions || []).join(", ");
    exclEl.value = (res.excludedDomains || []).join("\n");
    enabledEl.checked = res.enabled !== false;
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
