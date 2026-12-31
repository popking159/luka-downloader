const api = typeof browser !== "undefined" ? browser : chrome;

async function init() {
  const statusBadge = document.getElementById("statusBadge");
  const activeInfo = document.getElementById("activeInfo");
  const enabledToggle = document.getElementById("enabledToggle");
  const grabBtn = document.getElementById("grabBtn");
  const excludeBtn = document.getElementById("excludeBtn");
  const mediaList = document.getElementById("mediaList");
  const optionsLink = document.getElementById("optionsLink");

  api.storage.local.get({ enabled: true, excludedDomains: [] }, (res) => {
    enabledToggle.checked = res.enabled !== false;
  });

  enabledToggle.addEventListener("change", () => {
    api.storage.local.set({ enabled: enabledToggle.checked });
  });

  optionsLink.addEventListener("click", (e) => {
    e.preventDefault();
    api.runtime.openOptionsPage();
  });

  api.runtime.sendMessage({ type: "GET_HEALTH" }, (res) => {
    if (res && res.online) {
      statusBadge.textContent = "Online";
      statusBadge.className = "badge online";
      activeInfo.textContent = `${res.activeCount || 0} active`;
    } else {
      statusBadge.textContent = "Offline";
      statusBadge.className = "badge offline";
      activeInfo.textContent = "Start desktop app";
    }
  });

  const [tab] = await new Promise((resolve) => api.tabs.query({ active: true, currentWindow: true }, resolve));
  if (!tab) return;

  grabBtn.addEventListener("click", () => {
    api.runtime.sendMessage({ type: "GRAB_PAGE", pageUrl: tab.url });
    window.close();
  });

  excludeBtn.addEventListener("click", () => {
    try {
      const host = new URL(tab.url).hostname.toLowerCase();
      api.storage.local.get({ excludedDomains: [] }, (res) => {
        const list = res.excludedDomains || [];
        if (!list.includes(host)) {
          list.push(host);
          api.storage.local.set({ excludedDomains: list });
        }
        excludeBtn.textContent = "Excluded ✓";
      });
    } catch { /* ignore */ }
  });

  api.runtime.sendMessage({ type: "GET_TAB_MEDIA", tabId: tab.id }, (res) => {
    const items = (res && res.media) || [];
    if (!items.length) return;
    mediaList.innerHTML = "";
    items.forEach((m) => {
      const li = document.createElement("li");
      const span = document.createElement("span");
      span.className = "media-url";
      span.title = m.url;
      span.textContent = m.url.split("/").pop()?.split("?")[0] || m.url;

      const btn = document.createElement("button");
      btn.className = "send-btn";
      btn.textContent = "Send";
      btn.addEventListener("click", () => {
        api.runtime.sendMessage({ type: "SEND_DOWNLOAD", url: m.url, referer: tab.url, isMedia: true });
        btn.textContent = "Sent";
      });

      li.appendChild(span);
      li.appendChild(btn);
      mediaList.appendChild(li);
    });
  });
}

document.addEventListener("DOMContentLoaded", init);
