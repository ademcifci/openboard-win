/* Same choice as applyTheme in main.ts, made before the first paint so dark users get no white flash. */
try { var t = JSON.parse(localStorage.getItem("openboard.ui.settings")).theme; } catch (e) {}
document.documentElement.dataset.theme = t === "light" || t === "dark" ? t : matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
