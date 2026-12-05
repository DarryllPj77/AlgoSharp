// Accounts and My Problems sync for the static app: Neon Managed Better Auth and the Neon Data API, called from Blazor
// (Services/NeonAuth.cs, Services/DataApiSyncTransport.cs) through JS interop.
// Bundled by scripts/netlify-build.sh into js/neon-auth.js. Every function answers { ok, value, error } and never
// throws, so the C# side has one shape to read. Passwords pass through here to Neon only; nothing is stored or logged.
import { createClient } from '@neon/neon-js';

let client = null, auth = null;
const listeners = new Set();

export function init(authUrl, dataUrl) {
  if (client) return;
  client = createClient({ auth: { url: authUrl }, dataApi: { url: dataUrl } });
  auth = client.auth;
}

const message = e => e?.message || e?.error?.message || e?.code || 'Something went wrong. Please try again.';

async function call(work) {
  try {
    return { ok: true, value: (await work()) ?? null, error: null };
  } catch (e) {
    return { ok: false, value: null, error: message(e) };
  }
}

const userOf = data => data?.user ? { id: data.user.id, email: data.user.email, name: data.user.name || '' } : null;

async function changed() {
  const s = await session();
  for (const l of listeners) l.invokeMethodAsync('OnAuthChanged').catch(() => listeners.delete(l));
  return s;
}

export async function session() {
  try {
    const { data } = await auth.getSession();
    return userOf(data);
  } catch {
    return null;
  }
}

export function subscribe(dotnet) { listeners.add(dotnet); }
export function unsubscribe(dotnet) { listeners.delete(dotnet); }

export const signIn = (email, password) => call(async () => {
  await auth.signIn.email({ email, password });
  return userOf({ user: (await changed()) });
});

export const signUp = (name, email, password) => call(async () => {
  await auth.signUp.email({ name, email, password });
  return userOf({ user: (await changed()) });
});

export const signOut = () => call(async () => {
  await auth.signOut();
  await changed();
});

export const updateName = name => call(async () => {
  await auth.updateUser({ name });
  await changed();
});

export const changePassword = (currentPassword, newPassword) => call(async () => {
  await auth.changePassword({ currentPassword, newPassword, revokeOtherSessions: true });
});

export const requestPasswordReset = (email, redirectTo) => call(async () => {
  await auth.requestPasswordReset({ email, redirectTo });
});

export const resetPassword = (token, newPassword) => call(async () => {
  await auth.resetPassword({ token, newPassword });
});

// My Problems sync: one round of sync.sync_library (pushes up, changes since the cursor down). The Data API sends the
// signed-in user's token; the function takes the account from it, never from these arguments.
export const syncLibrary = (pushesJson, cursor) => call(async () => {
  const { data, error } = await client.schema('sync').rpc('sync_library', { pushes: JSON.parse(pushesJson), since: cursor });
  if (error) throw error;
  return JSON.stringify(data);
});
// Usernames (profile schema): unique per account, so people can sign in with one instead of their email.
// Right after a quiet spell the Data API's fresh database connection can miss the signed-in user for a moment
// ("Sign in first."), so that answer is tried again twice, as the sync does.
const wait = ms => new Promise(r => setTimeout(r, ms));
async function profileRpc(fn, args) {
  for (const pause of [0, 1000, 2500]) {
    if (pause) await wait(pause);
    const { data, error } = await client.schema('profile').rpc(fn, args);
    if (!error) return data;
    if (!/Sign in first/.test(error.message ?? '') || pause === 2500) throw error;
  }
}

export const myUsername = () => call(() => profileRpc('my_username', {}));
export const setUsername = name => call(() => profileRpc('set_username', { new_name: name }));

// Sign in with a username: the site's Netlify Function returns the account's email only once the password is right,
// then the usual email sign-in follows.
export const signInWithUsername = (username, password) => call(async () => {
  const r = await fetch('/.netlify/functions/username-sign-in', {
    method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ username, password }),
  });
  const body = await r.json().catch(() => ({}));
  if (!r.ok || !body.email) throw new Error(body.error || 'Wrong username or password.');
  await auth.signIn.email({ email: body.email, password });
  return userOf({ user: (await changed()) });
});