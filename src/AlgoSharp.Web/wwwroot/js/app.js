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

// Library visualizer, focus mode: size whatever canvas the stage shows (graph, tree, array, stack, list, table, map,
// and any added later) to the stage. The drawing is laid out at width W/k and scaled by k, so width-filling canvases
// keep their proportions and fixed-size ones grow only as far as they still fit. k is at most maxScale; a drawing that
// would need shrinking below minScale is shown at full size instead and the stage scrolls both ways (.scroll).
// CSS decides when it applies: only while the box has a height and its inner element is position: absolute
// (.workspace.focus at 1400px and wider); otherwise any scale is removed.
const maxScale = 2.6, minScale = 0.8;
export function fitStage(selector) {
    const box = document.querySelector(selector);
    if (!box || box.dataset.fitWatch) return;
    box.dataset.fitWatch = "1";
    const inner = box.firstElementChild;
    if (!inner) return;
    let frame = 0, lastKey = "";
    const reset = () => {
        inner.style.width = ""; inner.style.transform = "";
        box.classList.remove("fitted", "scroll"); lastKey = "";
    };
    // Size the drawing needs when laid out at width L, in unscaled px: the furthest right and bottom edge of anything
    // inside that draws something (text or a leaf, or a box with a border or background; invisible layout boxes are
    // skipped), since content can spill out of its box (a long list, a wide table). Rects include the current
    // transform, so they're divided by the scale in effect right now (mid-transition too).
    const paints = (el) => {
        const cs = getComputedStyle(el);
        return parseFloat(cs.borderTopWidth) > 0 || parseFloat(cs.borderLeftWidth) > 0
            || (cs.backgroundColor !== "rgba(0, 0, 0, 0)" && cs.backgroundColor !== "transparent")
            || cs.backgroundImage !== "none";
    };
    const measure = (L) => {
        inner.style.width = `${L}px`;
        const k = new DOMMatrixReadOnly(getComputedStyle(inner).transform).a || 1;
        const r0 = inner.getBoundingClientRect();
        let right = 0, bottom = 0;
        for (const el of inner.querySelectorAll("*")) {
            const r = el.getBoundingClientRect();
            if (!r.width && !r.height) continue;
            if (el.firstElementChild && !paints(el)) continue; // an invisible layout box, often wider than its drawing
            if (r.right > right) right = r.right;
            if (r.bottom > bottom) bottom = r.bottom;
        }
        return {
            w: Math.max(inner.offsetWidth, (right - r0.left) / k),
            h: Math.max(inner.offsetHeight, (bottom - r0.top) / k),
        };
    };
    const fit = () => {
        frame = 0;
        if (!box.isConnected) { stop(); return; }
        const W = box.clientWidth, H = box.clientHeight;
        if (!W || !H || getComputedStyle(inner).position !== "absolute") { reset(); return; }
        let m = measure(W);
        let k = m.h > 0 ? Math.min(maxScale, H / m.h) : 1;
        let fits = false;
        for (let i = 0; i < 14 && k >= minScale; i++) {
            m = measure(W / k);
            if (m.h * k <= H + 0.5 && m.w <= W / k + 1) { fits = true; break; }
            k = Math.min(k * 0.94, H / m.h, (W / m.w) * k);
        }
        let top = 0;
        if (fits) top = Math.max(0, (H - m.h * k) / 2);
        else { k = 1; m = measure(W); } // too big to fit legibly: full size, the stage scrolls
        box.classList.toggle("scroll", !fits);
        const key = `${W}|${H}|${k.toFixed(3)}|${Math.round(top)}|${fits}`;
        if (key !== lastKey) {
            inner.style.transform = `translate(0, ${top}px) scale(${k})`;
            lastKey = key;
        }
        box.classList.add("fitted");
    };
    const schedule = () => { if (!frame) frame = requestAnimationFrame(fit); };
    const ro = new ResizeObserver(schedule);
    ro.observe(box);
    ro.observe(inner);
    // Content can grow past the wrapper without resizing it (a longer list, a new table row): refit when nodes
    // come or go. Batched to one fit per frame.
    const mo = new MutationObserver(schedule);
    mo.observe(inner, { childList: true, subtree: true });
    const stop = () => { ro.disconnect(); mo.disconnect(); window.removeEventListener("resize", schedule); };
    window.addEventListener("resize", schedule, { passive: true });
    schedule();
}

// Library visualizer, focus mode: the center column reaches the bottom of the window. Its height in app.css is
// 100dvh - --fill-top; this keeps --fill-top equal to the column's distance from the top of the page plus the
// workspace's bottom padding, so it stays right when the header grows (the focus bar wrapping onto two rows).
export function fillToBottom(selector) {
    const el = document.querySelector(selector);
    if (!el || el.dataset.fillWatch) return;
    el.dataset.fillWatch = "1";
    const ws = el.parentElement;
    let frame = 0;
    const update = () => {
        frame = 0;
        if (!el.isConnected) { stop(); return; }
        const pad = ws ? parseFloat(getComputedStyle(ws).paddingBottom) || 0 : 0;
        const top = el.getBoundingClientRect().top + window.scrollY;
        el.style.setProperty("--fill-top", `${Math.ceil(top + pad + 2)}px`);
    };
    const schedule = () => { if (!frame) frame = requestAnimationFrame(update); };
    const ro = new ResizeObserver(schedule);
    const header = document.querySelector(".viz-header");
    if (header) ro.observe(header);
    ro.observe(document.body);
    const stop = () => { ro.disconnect(); window.removeEventListener("resize", schedule); };
    window.addEventListener("resize", schedule, { passive: true });
    schedule();
}
