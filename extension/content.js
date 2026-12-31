(() => {
  const api = typeof browser !== "undefined" ? browser : chrome;
  let enabled = true;
  let interceptMagnets = true;
  let showOverlay = true;
  let excludedDomains = [];

  function isExcluded() {
    const host = location.hostname.toLowerCase();
    return excludedDomains.some((d) => {
      const clean = d.trim().toLowerCase();
      return clean && (host === clean || host.endsWith("." + clean));
    });
  }

  function showToast(text, isWarning = false) {
    let existing = document.getElementById("luka-downloader-toast");
    if (existing) existing.remove();

    const toast = document.createElement("div");
    toast.id = "luka-downloader-toast";
    toast.textContent = text;
    Object.assign(toast.style, {
      position: "fixed",
      right: "20px",
      bottom: "20px",
      zIndex: "2147483647",
      background: isWarning ? "#7C2D12" : "#0F172A",
      color: "#F8FAFC",
      border: isWarning ? "1px solid #F97316" : "1px solid #38BDF8",
      borderRadius: "8px",
      padding: "10px 14px",
      fontSize: "13px",
      fontWeight: "600",
      fontFamily: "Segoe UI, sans-serif",
      boxShadow: "0 8px 24px rgba(0,0,0,0.45)",
      pointerEvents: "none",
      transition: "opacity 0.25s ease"
    });
    document.documentElement.appendChild(toast);
    setTimeout(() => {
      toast.style.opacity = "0";
      setTimeout(() => toast.remove(), 280);
    }, 2500);
  }

  function handleMagnetClick(e) {
    if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
    if (!enabled || !interceptMagnets || isExcluded()) return;

    const target = e.target && e.target.closest ? e.target.closest("a[href]") : null;
    if (!target || target.dataset.lukaBypass === "1") return;

    const rawHref = (target.getAttribute("href") || target.href || "").trim();
    if (!/^magnet:/i.test(rawHref)) return;

    e.preventDefault();
    e.stopPropagation();
    e.stopImmediatePropagation();

    try {
      api.runtime.sendMessage(
        { type: "SEND_TORRENT", url: rawHref, referer: location.href },
        (res) => {
          if (api.runtime && api.runtime.lastError) {
            showToast("Luka Downloader is offline — opening default magnet handler...", true);
            window.location.href = rawHref;
            return;
          }
          if (res && res.ok) {
            showToast("🧲 Sent magnet link to Luka Downloader");
          } else {
            showToast("Luka Downloader is offline — opening default magnet handler...", true);
            window.location.href = rawHref;
          }
        }
      );
    } catch {
      showToast("Luka Downloader is offline — opening default magnet handler...", true);
      window.location.href = rawHref;
    }
  }

  function attachButton(video) {
    if (!showOverlay || isExcluded()) return;
    if (video.dataset.lukaAttached) return;
    const rect = video.getBoundingClientRect();
    if (rect.width < 180 || rect.height < 100) return;

    video.dataset.lukaAttached = "1";
    const btn = document.createElement("button");
    btn.textContent = "↓ Luka";
    btn.title = "Download video with Luka Downloader";
    Object.assign(btn.style, {
      position: "absolute",
      top: "10px",
      right: "10px",
      zIndex: "2147483640",
      background: "linear-gradient(135deg, #4F46E5, #06B6D4)",
      color: "#FFFFFF",
      border: "none",
      borderRadius: "6px",
      padding: "5px 10px",
      fontSize: "12px",
      fontWeight: "600",
      fontFamily: "Segoe UI, sans-serif",
      cursor: "pointer",
      opacity: "0",
      transition: "opacity 0.2s ease",
      boxShadow: "0 2px 8px rgba(0,0,0,0.35)"
    });

    const parent = video.parentElement;
    if (!parent) return;
    if (getComputedStyle(parent).position === "static") {
      parent.style.position = "relative";
    }
    parent.appendChild(btn);

    parent.addEventListener("mouseenter", () => { btn.style.opacity = "0.92"; });
    parent.addEventListener("mouseleave", () => { btn.style.opacity = "0"; });

    btn.addEventListener("click", (e) => {
      e.preventDefault();
      e.stopPropagation();
      const src = video.currentSrc || video.src || location.href;
      api.runtime.sendMessage({
        type: "SEND_DOWNLOAD",
        url: src,
        referer: location.href,
        isMedia: true
      });
      const oldText = btn.textContent;
      btn.textContent = "Sent ✓";
      setTimeout(() => { btn.textContent = oldText; }, 1600);
    });
  }

  function scanVideos() {
    document.querySelectorAll("video").forEach(attachButton);
  }

  document.addEventListener("click", handleMagnetClick, true);

  if (api.storage && api.storage.onChanged) {
    api.storage.onChanged.addListener((changes, area) => {
      if (area !== "local") return;
      if (changes.enabled) enabled = changes.enabled.newValue !== false;
      if (changes.interceptMagnets) interceptMagnets = changes.interceptMagnets.newValue !== false;
      if (changes.showVideoButton) showOverlay = changes.showVideoButton.newValue !== false;
      if (changes.excludedDomains) excludedDomains = changes.excludedDomains.newValue || [];
    });
  }

  api.storage.local.get(
    { enabled: true, interceptMagnets: true, showVideoButton: true, excludedDomains: [] },
    (res) => {
      enabled = res.enabled !== false;
      interceptMagnets = res.interceptMagnets !== false;
      showOverlay = res.showVideoButton !== false;
      excludedDomains = res.excludedDomains || [];
      if (!showOverlay || isExcluded()) return;
      scanVideos();
      const observer = new MutationObserver(() => scanVideos());
      observer.observe(document.documentElement, { childList: true, subtree: true });
    }
  );
})();
