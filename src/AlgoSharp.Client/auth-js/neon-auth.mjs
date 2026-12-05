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