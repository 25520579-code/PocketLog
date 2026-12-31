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

  // 3. Auto-fetch latest GitHub Release info (version, file size, direct asset URL)
  const apiUrl = "https://api.github.com/repos/25520579-code/PocketLog/releases/latest";
  fetch(apiUrl, { headers: { Accept: "application/vnd.github+json" } })
    .then((res) => (res.ok ? res.json() : null))
    .then((release) => {
      if (!release) return;
      const tag = release.tag_name || "v1.0.0";
      const versionEl = document.getElementById("heroVersion");
      if (versionEl) versionEl.textContent = tag;

      const assets = Array.isArray(release.assets) ? release.assets : [];
      const winAsset =
        assets.find((a) => /win64.*\.zip$/i.test(a.name)) ||
        assets.find((a) => /\.zip$/i.test(a.name)) ||
        assets.find((a) => /\.exe$/i.test(a.name));

      if (winAsset && winAsset.browser_download_url) {
        const mb = (winAsset.size / (1024 * 1024)).toFixed(1);
        const primaryBtn = document.getElementById("primaryDownloadBtn");
        const sectionBtn = document.getElementById("sectionDownloadBtn");
        const sizeEl = document.getElementById("heroFileSize");
        const noteEl = document.getElementById("releaseNoteLine");

        if (primaryBtn) primaryBtn.href = winAsset.browser_download_url;
        if (sectionBtn) {
          sectionBtn.href = winAsset.browser_download_url;
          const span = sectionBtn.querySelector("span");
          if (span) span.textContent = `Tải ${winAsset.name} (${mb} MB)`;
        }
        if (sizeEl) sizeEl.textContent = `Gói ${mb} MB (.ZIP)`;
        if (noteEl) {
          const dateStr = release.published_at
            ? new Date(release.published_at).toLocaleDateString("vi-VN")
            : "";
          noteEl.textContent = `Phiên bản ${tag}${dateStr ? " • Cập nhật " + dateStr : ""} • ${mb} MB • Tải trực tiếp từ GitHub Releases`;
        }
      }
    })
    .catch(() => {
      // Fallback href already points to /releases/latest/download/PocketLog-Win64.zip
    });
})();
