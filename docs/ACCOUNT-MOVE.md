# Moving existing accounts to Neon Auth (migration Phase 6)

Old accounts live in ASP.NET Identity (`public."AspNetUsers"`). Their password hashes use Identity's PBKDF2 format,
which Better Auth cannot check, so passwords do not move. Each person gets a Neon Auth user with the same email and no
password, and sets a new password once through "Forgot it?" (Better Auth adds the password to the account when the reset
link is used). The sign-in page says this to anyone who had an account before December 2026.

There is no library data to copy from the database: the server-side sync (M4.4) never shipped, so problems stayed in
each browser's own storage on `algosharp.onrender.com`. Browsers keep that storage per site, so the Netlify app cannot
see it. To bring problems over, use Export on My Problems at Render, then Import on Netlify; the first sync uploads
them. Render keeps serving My Problems until Phase 7, and the cutover notice should say this.

## Steps

1. Back up the branch that holds Neon Auth (`migration`, `br-steep-scene-bij760cb`) just before. Neon only snapshots
   root branches, so make a child branch instead (done on 2026-12-05: `migration-before-account-move`).
2. List who to move, on the copy of production (no output kept anywhere else):

   ```sql
   select a."Email", a."UserName"
   from "AspNetUsers" a
   where not exists (select 1 from neon_auth."user" u where lower(u.email) = lower(a."Email"))
   order by a."CreatedAt";
   ```

   Compare the count with production (`select count(*) from "AspNetUsers"` on `main`): anyone who signed up on Render
   after the copy must be added too.
3. For each row, create the Neon Auth user (Neon API `POST /projects/{project}/branches/{branch}/auth/users`, or the
   Neon MCP `create_auth_user`) with `email = Email`, `name = UserName`. This sends no email.
4. Check the result:

   ```sql
   select count(*) as moved
   from "AspNetUsers" a
   join neon_auth."user" u on lower(u.email) = lower(a."Email");
   ```

5. Optional, separately approved: send each moved person a reset email (Forgot it? with their address, or the Better Auth
   `request-password-reset` endpoint). Emails come from Neon's shared sender (`auth@mail.myneon.app`, "Neon Auth") until a
   custom email provider is set up.
6. Keep the Identity tables read-only until Phase 7 ends; delete them afterwards.

## Tested

On the `migration` branch with a test account created without a password: sign-in is refused, "Forgot it?" creates a
reset token, the reset link sets a password, and the account then signs in and syncs My Problems.
