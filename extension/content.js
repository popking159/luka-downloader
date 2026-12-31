(() => {
  const api = typeof browser !== "undefined" ? browser : chrome;
  let showOverlay = true;
  let excludedDomains = [];

  function isExcluded() {
    const host = location.hostname.toLowerCase();
    return excludedDomains.some((d) => {
      const clean = d.trim().toLowerCase();
      return clean && (host === clean || host.endsWith("." + clean));
    });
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

  api.storage.local.get({ showVideoButton: true, excludedDomains: [] }, (res) => {
    showOverlay = res.showVideoButton !== false;
    excludedDomains = res.excludedDomains || [];
    if (!showOverlay || isExcluded()) return;
    scanVideos();
    const observer = new MutationObserver(() => scanVideos());
    observer.observe(document.documentElement, { childList: true, subtree: true });
  });
})();
