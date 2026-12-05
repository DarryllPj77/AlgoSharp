# Migration plan: AlgoSharp on Netlify + Neon (no server of our own)

Status: proposal, not started. Written 2026-12-05.

## Goal

Run all of AlgoSharp without a server of our own:

- **Netlify** serves the landing page and the whole app as static files.
- **The browser** runs everything that is C#: the visualizers, compiling Solve It code, running it, the replay.
- **Neon** keeps the data and handles accounts: Managed Better Auth for sign-in, the Data API for My Problems sync,
  Row-Level Security (RLS) so each user only ever reaches their own rows.

Render (Blazor Server in Docker) is retired at the end, after a period where it stays up as a fallback.

## Today vs. target

| Part | Today (Render) | Target |
|---|---|---|
| Landing page | Netlify (`netlify.toml`), Render redirects `/` there (commit ca9e72d, not pushed) | Unchanged |
| Library, 24 visualizers | Blazor Server: `AlgoSharp.Core` works out each step on Render, sent over a live SignalR connection | Blazor WebAssembly: the same components and `AlgoSharp.Core` run in the browser |
| Solve It: compile | Render: Roslyn (`Playground/Compilation`: `CodeCompiler`, `Instrumenter`, `SafetyAnalyzer`) | Browser: Roslyn in WebAssembly, in a Web Worker, loaded only when Solve It opens |
| Solve It: run, tests, replay, race | Browser: `AlgoSharp.Wasm` worker (`Sandbox:Mode=Browser`) | Unchanged |
| Reference answers (`Playground/References.cs`) | Render | Browser (fine for practice: nothing is graded for stakes) |
| Import problems (`ProblemImporter`, `ImportSchema`) | Render | Browser |
| Accounts | ASP.NET Identity + EF Core on Neon, cookie sign-in | Neon Managed Better Auth (email + password, password reset, optional email verification and Google/GitHub) through its JavaScript SDK |
| My Problems sync (M4.4: `SyncItem`, `SyncAccount`, `SyncStore`) | Render API, EF Core | Neon Data API + RLS, with two SQL functions for the parts that must be atomic |
| Rate limits, quotas (`Quotas`, `CompileGate`, `ResourceProtection`) | Render | Not needed for compile/run (it happens on the user's device); storage quotas move into SQL |

## Phases

Each phase ends in something that works and can ship on its own. Estimates assume one developer working on it full
time; total about 3 to 4 weeks.

### Phase 0: preparation (1 day)

- Decide what happens to M4.4 (still uncommitted): either commit it and ship it on Render first, or fold its design
  into Phase 5. Its sync model (per-account revision counter, tombstones, size quotas) carries over either way.
- Create a Neon branch `migration` from production for all work and tests; production data is not touched until
  Phase 6.
- Work on a git branch; every push gets a Netlify deploy preview.

### Phase 1: split the code for the browser (2 to 3 days)

- New project `AlgoSharp.Client` (`Microsoft.NET.Sdk.BlazorWebAssembly`).
- Move what can run in a browser: `Components/` (pages, `Viz/`, `Problems/`, `Layout/`, `Shared/`), the services
  `Player`, `CSharpHighlighter`, `LocalLibrary`, `ProblemDraft`, `SoundCues`, `StepSounds`, `BrowserRunner`, and the
  JS in `wwwroot/js`.
- Check that `AlgoSharp.Core`, `AlgoSharp.Tracing` and the browser-safe parts of `AlgoSharp.Playground` build for
  `browser-wasm`. Leave out what only a server needs: `SandboxExecutor`, `RemoteExecutor`, `CompileGate`, `Quotas`,
  `Hosting/*`, `ReconnectModal`, `RevalidatingAuthStateProvider`.
- Done when: the client app builds and the existing `AlgoSharp.Core.Tests` still pass.

### Phase 2: Library and visualizers on Netlify (2 to 3 days). First milestone to ship.

- Pages `/library`, `/visualize/{id}` and the problem list work with no server and no account.
- Netlify: publish the client app's output next to the landing page. Replace the catch-all redirect to Render with an
  SPA fallback (`/* /index.html 200`), keeping `/` as the landing page.
- Turn on Brotli-compressed, fingerprinted framework files with long caching; show a light loading state on first visit.
- Solve It, My Problems and sign-in still link to Render during this phase.
- Done when: all 24 visualizers play, step and change speed the same as on Render (compare side by side), on desktop
  and phone, with no console errors.

### Phase 3: Solve It compiles in the browser (4 to 5 days)

- Load Roslyn (`Microsoft.CodeAnalysis.CSharp`) as a lazily loaded assembly, only on Solve It pages.
- `CodeCompiler.LoadReferences` reads `TRUSTED_PLATFORM_ASSEMBLIES` from disk today. In the browser, ship the needed
  reference assemblies as static files and load them with `MetadataReference.CreateFromImage`.
- Compile in a Web Worker so the page never freezes; then hand the compiled bytes to the existing `AlgoSharp.Wasm`
  run worker exactly as today.
- Keep `SafetyAnalyzer` and `Instrumenter` unchanged: the replay needs the same hooks.
- First press of Run shows a progress bar for the one-time download (expected 10 to 20 MB; measure it).
- Done when: every one of the 28 problems passes its tests with a correct solution and fails with a wrong one, the
  replay and the race match Render, and the first compile and later compile times are measured and written down.

### Phase 4: accounts with Neon Managed Better Auth (3 to 4 days)

- Enable Managed Better Auth on the Neon project: email and password, password reset by email; decide on email
  verification and Google/GitHub sign-in (see open decisions).
- Use Neon's JavaScript SDK from Blazor through a small JS interop wrapper; a client-side
  `AuthenticationStateProvider` reads the session.
- Rebuild the account pages on it: `Login`, `Register`, `Profile`, `EditProfile`, `ChangePassword`, `Security`,
  `UserMenu`. Usernames: use Better Auth's username support if Neon offers it, otherwise a `profile` table keyed by
  the auth user id.
- Done when: sign up, sign in, sign out, change password and reset password work on the deploy preview against the
  `migration` branch.

### Phase 5: My Problems sync through the Data API (3 to 4 days)

- Tables `sync_item` and `sync_account` (same columns as today's `SyncItem` / `SyncAccount`), `user_id` set from
  `auth.user_id()`.
- RLS on both tables: a user can only select, insert and update rows where `user_id = auth.user_id()`. The Data API
  role gets no other grants.
- Two SQL functions called through the Data API for what must be atomic: `sync_push(changes jsonb)` (bumps the
  account's revision, writes items and tombstones, enforces the byte and problem quotas, rejects on overflow) and
  `sync_pull(since bigint)`.
- Port the browser side of `LibrarySync` / `store.js` to these calls; keep the offline-first local library.
- Done when: two browsers on one account stay in sync (add, edit, delete, offline then online), and a test proves
  user A cannot read or change user B's rows through the Data API.

### Phase 6: move existing accounts and data (1 to 2 days)

- Old passwords are stored as ASP.NET Identity hashes, which Better Auth cannot check. For each existing user:
  create the Better Auth user with the same email, then send a password reset email.
- Copy their synced problems and progress into the new tables under the new user id (a one-off SQL script, run on a
  branch first, then on production with a snapshot taken just before).
- Keep the old Identity tables read-only until everyone has had the chance to reset; delete them later.
- Done when: a sample of migrated accounts sign in after reset and see their problems.

### Phase 7: cutover and retiring Render (1 day, plus a 2-week watch)

- Point everything at Netlify. Change Render to send every path to the same path on Netlify (not only `/`).
- Watch for 2 weeks: errors in the browser console reports, Neon usage, sign-in failures.
- Then suspend the Render service. Keep `render.yaml` and the Docker files for local and self-hosted runs, or delete
  them if nobody needs that.

## Testing throughout

- Existing unit tests (`AlgoSharp.Core.Tests`, plus the sync tests) keep running in CI.
- Playwright end-to-end tests against each Netlify deploy preview: visualizers, one solved problem per topic, import,
  sign-up and sync.
- RLS tests with two test accounts on the `migration` Neon branch.
- Before each phase ships: Chrome, Edge, Firefox and a phone browser.

## Risks

| Risk | Mitigation |
|---|---|
| Roslyn in the browser is too big or slow on phones | Measure in Phase 3 before anything else depends on it; fallback is a tiny compile-only service (it never runs code) |
| Existing users lose access | Reset emails, the old tables kept read-only, and a short notice on the sign-in page |
| A data leak between users through the Data API | RLS on every table, no grants beyond them, automated two-account tests |
| Quotas can be bypassed from the browser | Enforce them inside `sync_push` in SQL, never only in the client |
| Neon Auth is newer than the alternatives | Keep the auth calls behind one small interop wrapper so the provider can be swapped |

## Rollback

Until Phase 7 ends, Render keeps running the current app. Rolling back means changing `netlify.toml` to send app
paths to Render again and pushing it; nothing on Render has to change.

## Open decisions

1. M4.4: ship it on Render first, or fold it into Phase 5?
2. Email verification at sign-up: on or off?
3. Google and GitHub sign-in: add now or later?
4. Usernames: keep them (as today) or sign in by email only?
5. A custom domain instead of `algosharp.netlify.app`?
