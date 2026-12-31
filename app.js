(function () {
  // 1. Light / Dark theme switcher
  const root = document.documentElement;
  const saved = localStorage.getItem("pocketlog-web-theme");
  if (saved === "dark" || saved === "light") {
    root.setAttribute("data-theme", saved);
  }

  const toggleBtn = document.getElementById("themeToggle");
  if (toggleBtn) {
    toggleBtn.addEventListener("click", () => {
      const next = root.getAttribute("data-theme") === "dark" ? "light" : "dark";
      root.setAttribute("data-theme", next);
      localStorage.setItem("pocketlog-web-theme", next);
    });
  }

  // 2. Interactive app preview tabs
  const tabs = document.querySelectorAll(".preview-tab");
  const panes = document.querySelectorAll(".preview-pane");
  tabs.forEach((tab) => {
    tab.addEventListener("click", () => {
      const target = tab.getAttribute("data-tab");
      tabs.forEach((t) => {
        const active = t === tab;
        t.classList.toggle("active", active);
        t.setAttribute("aria-selected", active ? "true" : "false");
      });
      panes.forEach((p) => {
        p.classList.toggle("active", p.getAttribute("data-pane") === target);
      });
    });
  });

  // 3. Auto-fetch latest GitHub Release info (Client + Server LAN compact SQLite)
  const apiUrl = "https://api.github.com/repos/25520579-code/PocketLog/releases/latest";
  fetch(apiUrl, { headers: { Accept: "application/vnd.github+json" } })
    .then((res) => (res.ok ? res.json() : null))
    .then((release) => {
      if (!release) return;
      const tag = release.tag_name || "v1.0.1";
      const versionEl = document.getElementById("heroVersion");
      if (versionEl) versionEl.textContent = tag;

      const assets = Array.isArray(release.assets) ? release.assets : [];
      const clientAsset =
        assets.find((a) => /^PocketLog-Win64\.zip$/i.test(a.name)) ||
        assets.find((a) => !/server/i.test(a.name) && /\.zip$/i.test(a.name));
      const serverAsset =
        assets.find((a) => /server.*lan.*\.zip$/i.test(a.name)) ||
        assets.find((a) => /server.*\.zip$/i.test(a.name));

      const parts = [];
      if (clientAsset && clientAsset.browser_download_url) {
        const mb = (clientAsset.size / (1024 * 1024)).toFixed(1);
        const primaryBtn = document.getElementById("primaryDownloadBtn");
        const sectionBtn = document.getElementById("sectionDownloadBtn");
        const sizeEl = document.getElementById("heroFileSize");

        if (primaryBtn) primaryBtn.href = clientAsset.browser_download_url;
        if (sectionBtn) {
          sectionBtn.href = clientAsset.browser_download_url;
          const span = sectionBtn.querySelector("span");
          if (span) span.textContent = `Tải App Client (${mb} MB)`;
        }
        if (sizeEl) sizeEl.textContent = `Client ${mb} MB (.ZIP)`;
        parts.push(`Client ${mb} MB`);
      }

      if (serverAsset && serverAsset.browser_download_url) {
        const smb = (serverAsset.size / (1024 * 1024)).toFixed(1);
        const serverBtn = document.getElementById("serverLanDownloadBtn");
        if (serverBtn) {
          serverBtn.href = serverAsset.browser_download_url;
          const span = serverBtn.querySelector("span");
          if (span) span.textContent = `Tải Server LAN (${smb} MB)`;
        }
        parts.push(`Server LAN ${smb} MB`);
      }

      const noteEl = document.getElementById("releaseNoteLine");
      if (noteEl && parts.length > 0) {
        const dateStr = release.published_at
          ? new Date(release.published_at).toLocaleDateString("vi-VN")
          : "";
        noteEl.textContent = `Phiên bản ${tag}${dateStr ? " • " + dateStr : ""} • ${parts.join(" • ")} • Tự động lấy từ GitHub Releases`;
      }
    })
    .catch(() => {
      // Fallback hrefs already point to /releases/latest/download/...
    });
})();
