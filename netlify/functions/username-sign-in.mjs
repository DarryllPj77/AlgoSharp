// Sign in with a username: Neon Auth only knows emails, so this finds the email that belongs to a username and hands
// it back to the browser, which then signs in with it as usual. The email is returned only after Neon Auth has
// accepted the password for it, so nobody can turn a username into an email address without that password.
//
// Needs USERNAME_LOOKUP_DATABASE_URL (Netlify environment variable, a secret): a connection string for the
// `username_lookup` database role, which can do nothing but run profile.email_for_username().
// NEON_AUTH_URL may override the Neon Auth address (defaults to the one in the app's appsettings.json).

const DEFAULT_AUTH_URL = 'https://ep-proud-cake-bi1b5xtt.neonauth.c-5.ap-southeast-1.aws.neon.tech/algosharp/auth';
const USERNAME = /^[A-Za-z0-9._-]{3,32}$/;
const WRONG = 'Wrong username or password.';

const reply = (status, body) => new Response(JSON.stringify(body), {
  status,
  headers: { 'content-type': 'application/json', 'cache-control': 'no-store' },
});

// One query over Neon's HTTP SQL endpoint (what @neondatabase/serverless uses), so the function needs no packages.
async function emailFor(username, databaseUrl) {
  const host = new URL(databaseUrl).hostname;
  const r = await fetch(`https://${host}/sql`, {
    method: 'POST',
    headers: { 'content-type': 'application/json', 'neon-connection-string': databaseUrl },
    body: JSON.stringify({ query: 'select profile.email_for_username($1) as email', params: [username] }),
  });
  if (!r.ok) throw new Error(`lookup failed with HTTP ${r.status}`);
  const { rows } = await r.json();
  return rows?.[0]?.email ?? null;
}

// Ask Neon Auth whether the password is right; on success end that throwaway session at once.
async function passwordIsRight(authUrl, origin, email, password, ip) {
  const headers = { 'content-type': 'application/json', origin };
  if (ip) headers['x-forwarded-for'] = ip;
  const r = await fetch(`${authUrl}/sign-in/email`, { method: 'POST', headers, body: JSON.stringify({ email, password, rememberMe: false }) });
  if (!r.ok) return { ok: false, status: r.status };
  const cookie = (r.headers.getSetCookie?.() ?? []).map(c => c.split(';')[0]).join('; ');
  if (cookie) await fetch(`${authUrl}/sign-out`, { method: 'POST', headers: { origin, cookie, 'content-type': 'application/json' }, body: '{}' }).catch(() => {});
  return { ok: true };
}

export default async (req, context) => {
  if (req.method !== 'POST') return reply(405, { error: 'Use POST.' });
  const databaseUrl = process.env.USERNAME_LOOKUP_DATABASE_URL;
  if (!databaseUrl) return reply(503, { error: 'Signing in with a username is not set up here. Use your email.' });

  let input;
  try { input = await req.json(); } catch { return reply(400, { error: 'Send a username and a password.' }); }
  const username = typeof input?.username === 'string' ? input.username.trim() : '';
  const password = typeof input?.password === 'string' ? input.password : '';
  if (!USERNAME.test(username) || password.length === 0 || password.length > 128) return reply(401, { error: WRONG });

  try {
    const email = await emailFor(username, databaseUrl);
    if (!email) return reply(401, { error: WRONG });
    const origin = new URL(req.url).origin;
    const check = await passwordIsRight(process.env.NEON_AUTH_URL || DEFAULT_AUTH_URL, origin, email, password, context?.ip);
    if (check.status === 429) return reply(429, { error: 'Too many attempts. Wait a minute and try again.' });
    if (!check.ok) return reply(401, { error: WRONG });
    return reply(200, { email });
  } catch (e) {
    console.error('username sign-in:', e.message); // never the username, email or password
    return reply(502, { error: "Couldn't check that username right now. Try your email instead." });
  }
};
