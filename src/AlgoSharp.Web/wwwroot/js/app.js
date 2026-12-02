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

export function registerShortcuts(dotnet) {
    const handler = (e) => {
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        const t = e.target;
        const typing = t && t.closest && t.closest("input, textarea, select, [contenteditable]");
        if (typing) {
            if (e.key === "Escape") t.blur();
            return;
        }
        const map = { " ": "toggle", "k": "toggle", "ArrowRight": "next", "l": "next", "ArrowLeft": "prev", "j": "prev", "Home": "first", "End": "last", "r": "reset", "/": "search" };
        const action = map[e.key];
        if (!action) return;
        e.preventDefault();
        dotnet.invokeMethodAsync("OnShortcut", action);
    };
    document.addEventListener("keydown", handler);
    return { dispose: () => document.removeEventListener("keydown", handler) };
}

export function scrollActiveLine(container) {
    if (!container) return;
    const line = container.querySelector(".code-line.active");
    if (!line) return;
    const top = line.offsetTop - container.clientHeight / 2 + line.clientHeight / 2;
    container.scrollTo({ top: Math.max(0, top), behavior: "smooth" });
}

export function focusElement(el) {
    el?.focus();
}

// Library visualizer: keep the center column (visualizer, step, playback) pinned below the header while the side
// columns scroll, but only while all of it fits on screen; otherwise the playback controls would be cut off.
export function pinWhenFits(selector) {
    const el = document.querySelector(selector);
    if (!el || el.dataset.pinWatch) return;
    el.dataset.pinWatch = "1";
    const right = el.parentElement?.querySelector(".panel-right");
    let header = 0, frame = 0;
    // The C# column (code, variables, complexity) is sized to the space left below its current top, so all three stay
    // on screen both before scrolling (below the page title) and once it is pinned under the header.
    const fitRight = () => {
        frame = 0;
        if (!right) return;
        const top = Math.max(right.getBoundingClientRect().top, header + 18);
        right.style.setProperty("--right-max", `${Math.floor(window.innerHeight - top - 18)}px`);
    };
    const onScroll = () => {
        if (!el.isConnected) { window.removeEventListener("scroll", onScroll); window.removeEventListener("resize", update); return; }
        if (!frame) frame = requestAnimationFrame(fitRight);
    };
    const update = () => {
        if (!el.isConnected) { onScroll(); return; }
        header = document.querySelector(".topbar")?.getBoundingClientRect().height ?? 0;
        // On the workspace so both sticky columns (visualizer and C# panel) share the same offset.
        (el.parentElement ?? el).style.setProperty("--pin-top", `${Math.round(header + 18)}px`);
        el.classList.toggle("pin", el.offsetHeight + header + 36 <= window.innerHeight);
        fitRight();
    };
    new ResizeObserver(update).observe(el);
    window.addEventListener("resize", update, { passive: true });
    window.addEventListener("scroll", onScroll, { passive: true });
    update();
}
