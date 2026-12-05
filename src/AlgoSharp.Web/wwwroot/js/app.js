// Small browser helpers. All algorithm logic and state lives in C#; this file only
// touches things Blazor cannot reach directly (theme persistence, global keys, scrolling).

const THEME_KEY = "algosharp-theme";

export function getTheme() {
    return document.documentElement.dataset.theme || "dark";
}

export function toggleTheme() {
    const next = getTheme() === "dark" ? "light" : "dark";
    document.documentElement.dataset.theme = next;
    try { localStorage.setItem(THEME_KEY, next); } catch { /* private mode */ }
    return next;
}

const PLAYER_KEYS = { " ": "toggle", "k": "toggle", "ArrowRight": "next", "l": "next", "ArrowLeft": "prev", "j": "prev", "Home": "first", "End": "last", "r": "reset", "/": "search" };

// Player shortcuts (Library, visualizers); extra adds page keys, e.g. { f: "focus" }.
export function registerShortcuts(dotnet, extra) {
    return registerKeys(dotnet, { ...PLAYER_KEYS, ...(extra || {}) });
}

// Single-key shortcuts outside text fields (the code editor included): key -> action passed to OnShortcut.
export function registerKeys(dotnet, map) {
    const handler = (e) => {
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        const t = e.target;
        const typing = t && t.closest && t.closest("input, textarea, select, [contenteditable]");
        if (typing) {
            if (e.key === "Escape") t.blur();
            return;
        }
        const action = map[e.key] ?? (e.key.length === 1 ? map[e.key.toLowerCase()] : undefined);
        if (!action) return;
        e.preventDefault();
        dotnet.invokeMethodAsync("OnShortcut", action);
    };
    document.addEventListener("keydown", handler);
    return { dispose: () => document.removeEventListener("keydown", handler) };
}

// Small UI preferences (focus mode per page), kept in localStorage.
export function getPref(key) {
    try { return localStorage.getItem(key); } catch { return null; }
}

export function setPref(key, value) {
    try { localStorage.setItem(key, value); } catch { /* private mode */ }
}

export function scrollActiveLine(container) {
    if (!container) return;
    const line = container.querySelector(".code-line.active");
    if (!line) return;
    // Measured against the scroll box itself (offsetTop would be relative to the nearest positioned ancestor, which is
    // the sticky center column in the Library), so the active line is centered in the code box.
    const offset = line.getBoundingClientRect().top - container.getBoundingClientRect().top + container.scrollTop;
    const top = offset - container.clientHeight / 2 + line.clientHeight / 2;
    container.scrollTo({ top: Math.max(0, top), behavior: "smooth" });
}

export function focusElement(el) {
    el?.focus();
}

// Library visualizer: keep the center column (visualizer + C# code) pinned below the header while the side columns
// scroll, but only while the visualizer and a usable code area (codeMin px) fit on screen;
// otherwise the column scrolls normally. Both sticky columns are sized to the space left below their current top, so
// they fit before scrolling (below the page title) and once pinned under the header.
// Matches the code card's min-height in app.css (160px on windows up to 900px tall).
const codeMin = () => (window.innerHeight <= 900 ? 160 : 220);
export function pinWhenFits(selector) {
    const el = document.querySelector(selector);
    if (!el || el.dataset.pinWatch) return;
    el.dataset.pinWatch = "1";
    const right = el.parentElement?.querySelector(".panel-right");
    const code = el.querySelector(".code-card");
    let header = 0, frame = 0;
    const room = (col) => Math.floor(window.innerHeight - Math.max(col.getBoundingClientRect().top, header + 18) - 18);
    const fit = () => {
        frame = 0;
        el.style.setProperty("--col-max", `${room(el)}px`);
        if (right) right.style.setProperty("--right-max", `${room(right)}px`);
    };
    const onScroll = () => {
        if (!el.isConnected) { window.removeEventListener("scroll", onScroll); window.removeEventListener("resize", update); return; }
        if (!frame) frame = requestAnimationFrame(fit);
    };
    const update = () => {
        if (!el.isConnected) { onScroll(); return; }
        header = document.querySelector(".topbar")?.getBoundingClientRect().height ?? 0;
        // On the workspace so both sticky columns share the same offset.
        (el.parentElement ?? el).style.setProperty("--pin-top", `${Math.round(header + 18)}px`);
        const needed = el.offsetHeight - (code ? code.offsetHeight - codeMin() : 0);
        el.classList.toggle("pin", needed + header + 36 <= window.innerHeight);
        fit();
    };
    new ResizeObserver(update).observe(el);
    window.addEventListener("resize", update, { passive: true });
    window.addEventListener("scroll", onScroll, { passive: true });
    update();
}
