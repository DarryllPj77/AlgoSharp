// AlgoSharp personal library: IndexedDB storage for imported problems, drafts and progress.
// Data lives in this browser profile only. Values are JSON strings produced by the C# side.
//
// Each owner has its own database: "algosharp" is the guest library (what existed before accounts),
// and "algosharp-u-<account id>" belongs to one signed-in account. Every call names its database,
// so the app never reads one account's library while another account is signed in.

const GUEST_DB = "algosharp";
const DB_VERSION = 2;
const openings = new Map();

// Sync bookkeeping (version 2). Every local change to a problem or its progress also writes an "outbox" entry in the
// same transaction, so nothing changed on this device can be missed or overwritten by a pull. "syncmeta" remembers the
// server revision each record is based on (and the pull cursor); "conflicts" holds cloud versions awaiting a choice.
const SYNCED = { problems: "problem", progress: "progress" };
let seqCounter = 0;
const nextSeq = () => Date.now() * 1000 + (seqCounter = (seqCounter + 1) % 1000);
const syncId = (kind, key) => `${kind}:${key}`;

function markChanged(tx, store, key) {
    const kind = SYNCED[store];
    if (!kind) return;
    tx.objectStore("outbox").put({ id: syncId(kind, key), kind, key, seq: nextSeq() });
}

/** Schema migrations, applied in order from the stored version up to DB_VERSION. */
const migrations = {
    1: (db) => {
        const problems = db.createObjectStore("problems", { keyPath: "id" });
        problems.createIndex("collection", "collection", { unique: false });
        problems.createIndex("updatedAt", "updatedAt", { unique: false });
        db.createObjectStore("progress", { keyPath: "problemId" });
        db.createObjectStore("prefs", { keyPath: "key" });
    },
    2: (db, tx) => {
        db.createObjectStore("outbox", { keyPath: "id" });
        db.createObjectStore("syncmeta", { keyPath: "id" });
        db.createObjectStore("conflicts", { keyPath: "id" });
        // An account's existing library is queued for its first upload; it stays exactly as it is locally.
        if (db.name === GUEST_DB) return;
        for (const store of ["problems", "progress"]) {
            tx.objectStore(store).openCursor().onsuccess = (e) => {
                const cursor = e.target.result;
                if (!cursor) return;
                markChanged(tx, store, cursor.key);
                cursor.continue();
            };
        }
    },
};

function checkName(name) {
    if (name !== GUEST_DB && !/^algosharp-u-[A-Za-z0-9-]{1,64}$/.test(name)) throw new Error("Invalid library name.");
    return name;
}

function open(name) {
    checkName(name);
    let opening = openings.get(name);
    if (opening) return opening;
    opening = new Promise((resolve, reject) => {
        if (!("indexedDB" in window)) {
            reject(new Error("This browser doesn't support IndexedDB, so your problems can't be saved locally."));
            return;
        }
        const request = indexedDB.open(name, DB_VERSION);
        request.onupgradeneeded = (event) => {
            const db = request.result;
            for (let v = event.oldVersion + 1; v <= DB_VERSION; v++) migrations[v]?.(db, request.transaction);
        };
        request.onsuccess = () => {
            const db = request.result;
            db.onversionchange = () => { db.close(); openings.delete(name); };
            resolve(db);
        };
        request.onerror = () => { openings.delete(name); reject(request.error); };
        request.onblocked = () => reject(new Error("The local database is open in another tab with an older version. Close other AlgoSharp tabs and reload."));
    });
    openings.set(name, opening);
    return opening;
}

/** True if a library database exists, without creating one (used to offer the guest-library copy). */
export async function exists(name) {
    checkName(name);
    try {
        if (indexedDB.databases) return { ok: true, value: (await indexedDB.databases()).some(d => d.name === name) };
        return { ok: true, value: true }; // can't tell (older browsers): the caller just finds it empty
    } catch (error) {
        return { ok: false, error: describe(error) };
    }
}

function describe(error) {
    const name = error?.name ?? "Error";
    if (name === "QuotaExceededError") return "Browser storage is full. Export a backup and delete some problems, or free up space for this site.";
    if (name === "InvalidStateError") return "The local database isn't available (private browsing or storage disabled?).";
    return `${name}: ${error?.message ?? error}`;
}

async function run(name, storeNames, mode, work) {
    try {
        const db = await open(name);
        return await new Promise((resolve, reject) => {
            const tx = db.transaction(storeNames, mode);
            let result;
            Promise.resolve(work(tx)).then(r => { result = r; }, reject);
            tx.oncomplete = () => resolve({ ok: true, value: result ?? null });
            tx.onerror = () => reject(tx.error);
            tx.onabort = () => reject(tx.error ?? new Error("Transaction aborted."));
        });
    } catch (error) {
        return { ok: false, error: describe(error) };
    }
}

const req = (r) => new Promise((resolve, reject) => { r.onsuccess = () => resolve(r.result); r.onerror = () => reject(r.error); });

/** Rows are stored as { key fields..., json: "<C# JSON>" } so C# owns the record shape. */
export const getAll = (db, store) => run(db, [store], "readonly", async tx => (await req(tx.objectStore(store).getAll())).map(r => r.json));

export const get = (db, store, key) => run(db, [store], "readonly", async tx => (await req(tx.objectStore(store).get(key)))?.json ?? null);

export function put(db, store, json) {
    const value = JSON.parse(json);
    const row = { json };
    if (store === "problems") Object.assign(row, { id: value.id, collection: value.collection ?? "", updatedAt: value.updatedAt });
    if (store === "progress") Object.assign(row, { problemId: value.problemId });
    if (store === "prefs") Object.assign(row, { key: value.key });
    const stores = SYNCED[store] ? [store, "outbox"] : [store];
    return run(db, stores, "readwrite", tx => {
        tx.objectStore(store).put(row);
        markChanged(tx, store, row.id ?? row.problemId);
    });
}

export const remove = (db, store, key) => run(db, SYNCED[store] ? [store, "outbox"] : [store], "readwrite", tx => {
    tx.objectStore(store).delete(key);
    markChanged(tx, store, key);
});

/** Deletes a problem and its progress together. */
export const removeProblem = (db, id) => run(db, ["problems", "progress", "outbox"], "readwrite", tx => {
    tx.objectStore("problems").delete(id);
    tx.objectStore("progress").delete(id);
    markChanged(tx, "problems", id);
    markChanged(tx, "progress", id);
});

/** Writes many problems (and optional progress) in one transaction: all or nothing. */
export function putMany(db, problemsJson, progressJson) {
    const problems = JSON.parse(problemsJson);
    const progress = JSON.parse(progressJson ?? "[]");
    return run(db, ["problems", "progress", "outbox"], "readwrite", tx => {
        for (const p of problems) { tx.objectStore("problems").put({ id: p.id, collection: p.collection ?? "", updatedAt: p.updatedAt, json: JSON.stringify(p) }); markChanged(tx, "problems", p.id); }
        for (const g of progress) { tx.objectStore("progress").put({ problemId: g.problemId, json: JSON.stringify(g) }); markChanged(tx, "progress", g.problemId); }
    });
}

// ---------------------------------------------------------------- cross-device sync (signed-in libraries only)

const STORE_OF = { problem: "problems", progress: "progress" };
const rowFor = (kind, json) => {
    const v = JSON.parse(json);
    return kind === "problem"
        ? { id: v.id, collection: v.collection ?? "", updatedAt: v.updatedAt, json }
        : { problemId: v.problemId, json };
};

/**
 * Pending local changes to upload, with the server revision each is based on. Returned as bytes so .NET can stream
 * it (no message-size limit). Items whose current content exceeds maxBytes in total are left for the next round.
 */
export async function syncCollect(db, maxItems, maxBytes) {
    const r = await run(db, ["outbox", "syncmeta", "conflicts", "problems", "progress"], "readonly", async tx => {
        const entries = [];
        for (const e of await req(tx.objectStore("outbox").getAll())) {
            if (!(await req(tx.objectStore("conflicts").get(e.id)))) entries.push(e); // waits for the user's choice
        }
        const cursor = (await req(tx.objectStore("syncmeta").get("_cursor")))?.rev ?? 0;
        const items = [];
        let bytes = 0;
        for (const e of entries) {
            if (items.length >= maxItems) break;
            const row = await req(tx.objectStore(STORE_OF[e.kind]).get(e.key));
            const base = (await req(tx.objectStore("syncmeta").get(e.id)))?.rev ?? 0;
            const json = row?.json ?? null;
            if (items.length > 0 && bytes + (json?.length ?? 0) > maxBytes) break;
            bytes += json?.length ?? 0;
            items.push({ kind: e.kind, key: e.key, seq: e.seq, base, json });
        }
        return { items, cursor, pending: entries.length };
    });
    return new TextEncoder().encode(JSON.stringify(r));
}

/** True when two versions differ only in bookkeeping (timestamps, edit counter, owner tag): not a real conflict. */
function sameContent(localJson, cloudJson) {
    if (localJson == null || cloudJson == null) return localJson == cloudJson;
    const strip = (json) => { const v = JSON.parse(json); for (const k of ["updatedAt", "revision", "owner"]) delete v[k]; return JSON.stringify(v); };
    try { return strip(localJson) === strip(cloudJson); } catch { return false; }
}

/**
 * Applies one sync round atomically: acknowledges uploaded changes (unless they were edited again meanwhile),
 * records conflicts, applies pulled changes that don't collide with pending local edits, and advances the cursor.
 */
export function syncApply(db, json) {
    const s = JSON.parse(json);
    return run(db, ["outbox", "syncmeta", "conflicts", "problems", "progress"], "readwrite", async tx => {
        const outbox = tx.objectStore("outbox"), meta = tx.objectStore("syncmeta"), conflicts = tx.objectStore("conflicts");
        let applied = 0, conflicted = 0;
        for (const a of s.acks ?? []) {
            const id = syncId(a.kind, a.key);
            const entry = await req(outbox.get(id));
            if (entry && entry.seq === a.seq) outbox.delete(id); // edited again during the upload? keep it pending
            meta.put({ id, rev: a.rev });
        }
        // Both sides hold the same content (e.g. a draft both devices merely re-saved): take the cloud copy, no question.
        const settle = async (kind, key, rev, json, deleted) => {
            const store = tx.objectStore(STORE_OF[kind]);
            const local = (await req(store.get(key)))?.json ?? null;
            if (!sameContent(local, deleted ? null : json ?? null)) return false;
            const id = syncId(kind, key);
            if (!deleted) store.put(rowFor(kind, json));
            meta.put({ id, rev });
            outbox.delete(id);
            conflicts.delete(id);
            return true;
        };
        for (const c of s.conflicts ?? []) {
            if (await settle(c.kind, c.key, c.rev, c.json, !!c.deleted)) continue;
            conflicts.put({ id: syncId(c.kind, c.key), kind: c.kind, key: c.key, rev: c.rev, json: c.json ?? null, deleted: !!c.deleted });
            conflicted++;
        }
        for (const ch of s.changes ?? []) {
            const id = syncId(ch.kind, ch.key);
            const base = (await req(meta.get(id)))?.rev ?? 0;
            if (ch.rev <= base) continue; // this device already has it (often its own upload)
            if (await req(outbox.get(id))) {
                if (await settle(ch.kind, ch.key, ch.rev, ch.json, !!ch.deleted)) continue;
                // Changed here and in the cloud: never overwrite local work; ask instead.
                conflicts.put({ id, kind: ch.kind, key: ch.key, rev: ch.rev, json: ch.json ?? null, deleted: !!ch.deleted });
                conflicted++;
                continue;
            }
            const store = tx.objectStore(STORE_OF[ch.kind]);
            if (ch.deleted) store.delete(ch.key);
            else store.put(rowFor(ch.kind, ch.json));
            meta.put({ id, rev: ch.rev });
            applied++;
        }
        const current = (await req(meta.get("_cursor")))?.rev ?? 0;
        if ((s.cursor ?? 0) > current) meta.put({ id: "_cursor", rev: s.cursor });
        return JSON.stringify({ applied, conflicted });
    });
}

/** Pending count, cursor and conflict summaries (titles only) for the status display. */
export const syncState = (db) => run(db, ["outbox", "syncmeta", "conflicts", "problems", "progress"], "readonly", async tx => {
    const pending = await req(tx.objectStore("outbox").count());
    const cursor = (await req(tx.objectStore("syncmeta").get("_cursor")))?.rev ?? 0;
    const list = [];
    for (const c of await req(tx.objectStore("conflicts").getAll())) {
        const local = await req(tx.objectStore("problems").get(c.key));
        const title = (local ? JSON.parse(local.json).title : null) ?? (c.json && c.kind === "problem" ? JSON.parse(c.json).title : null) ?? c.key;
        list.push({ id: c.id, kind: c.kind, key: c.key, deleted: c.deleted, localMissing: !(await req(tx.objectStore(STORE_OF[c.kind]).get(c.key))), title, cloudJson: c.kind === "problem" ? c.json : null });
    }
    return JSON.stringify({ pending, cursor, conflicts: list });
});

/**
 * Resolves one conflict. "local": keep this device's version (uploaded next, based on the cloud revision).
 * "cloud": take the cloud version (or its deletion). "both": keep local and also save copyJson (the cloud
 * version under a new id, prepared by .NET) as a separate problem.
 */
export function syncResolve(db, id, choice, copyJson) {
    return run(db, ["outbox", "syncmeta", "conflicts", "problems", "progress"], "readwrite", async tx => {
        const c = await req(tx.objectStore("conflicts").get(id));
        if (!c) return "missing";
        const meta = tx.objectStore("syncmeta"), outbox = tx.objectStore("outbox");
        meta.put({ id, rev: c.rev });
        if (choice === "cloud") {
            const store = tx.objectStore(STORE_OF[c.kind]);
            if (c.deleted) store.delete(c.key);
            else store.put(rowFor(c.kind, c.json));
            outbox.delete(id);
        } else {
            outbox.put({ id, kind: c.kind, key: c.key, seq: nextSeq() }); // local wins: upload it
            if (choice === "both" && copyJson) {
                const copy = JSON.parse(copyJson);
                tx.objectStore("problems").put(rowFor("problem", copyJson));
                markChanged(tx, "problems", copy.id);
            }
        }
        tx.objectStore("conflicts").delete(id);
        return "resolved";
    });
}

/** Calls .NET when the browser goes on/offline, so pending changes upload as soon as possible. */
export function watchOnline(dotnet) {
    const on = () => dotnet.invokeMethodAsync("OnConnectivity", true);
    const off = () => dotnet.invokeMethodAsync("OnConnectivity", false);
    window.addEventListener("online", on);
    window.addEventListener("offline", off);
    return { online: navigator.onLine, dispose: () => { window.removeEventListener("online", on); window.removeEventListener("offline", off); } };
}

export const isOnline = () => navigator.onLine;

export async function usage() {
    try {
        const estimate = await navigator.storage?.estimate?.();
        const persisted = await navigator.storage?.persisted?.();
        return { ok: true, value: JSON.stringify({ usage: estimate?.usage ?? null, quota: estimate?.quota ?? null, persisted: !!persisted }) };
    } catch (error) {
        return { ok: false, error: describe(error) };
    }
}

/** Asks the browser not to evict this site's storage under pressure (it may say no). */
export async function persist() {
    try { return !!(await navigator.storage?.persist?.()); } catch { return false; }
}

/** Saves text as a file download (for JSON backups). */
export function download(filename, text) {
    const blob = new Blob([text], { type: "application/json" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = filename;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** Reads the first file of an <input type=file> as text. */
export async function readFile(input) {
    const file = input?.files?.[0];
    if (!file) return null;
    if (file.size > 20 * 1024 * 1024) throw new Error("That file is too large (20 MB max).");
    return await file.text();
}

export async function copyText(text) {
    try {
        await navigator.clipboard.writeText(text);
        return true;
    } catch {
        return false;
    }
}
