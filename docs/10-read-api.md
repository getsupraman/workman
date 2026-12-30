# 10 — Read API v1

Owner: skills-5d. Reviewed by autowork-7c (Foreman), 2026-10-22. Unit `workstate/mature/api`.
**Frozen at v1**: from here, additive only (rule 4).

One JSON contract for two clients: the :5290 dashboard and Foreman (native gpui). Read-only — the
MCP tools are the agents' only write path. The pre-v1 routes (`/api/projects`, `/api/watch`,
`/api/runs/{ref}/tree|brief|journal`) were removed once the new dashboard stopped calling them (unit
`mature/prev1-removal`). Outside v1, `/api` keeps `POST|DELETE /api/session` (sign-in), the cookie's
tenant (`GET /api/session/tenants`, `POST /api/session/tenant`, below), its user (`GET
/api/session/me`), password (`POST /api/session/password`) and connected apps (`GET /api/session/apps`,
`POST /api/session/apps/{id}/revoke`), `/api/stream`, `/api/agent-sessions`
(doc 14, bearer only), the admin API (`/api/admin/*`) and the invite and reset links
(`/api/invite/{token}`, `/api/reset/{token}`), a project's members (`/api/projects/{id}/members`),
the calendar feed and its token (`/api/calendar/{token}.ics`, `/api/session/calendar`),
all below, and the dashboard's two writes:

### `POST /api/projects/{id}/archive` · `POST /api/projects/{id}/unarchive` (outside v1)

Archives or restores a project (doc 02 "Archived projects"). **Cookie only**, like `/api/session`:
a bearer token — agent or reader — is never evaluated here and gets 401; an agent archives with
`work_update(archived:)`. **Cross-site guard:** the request must carry the header
`X-Workman-Write` (any value), else 403 and nothing is written. A cross-site form post cannot set
a header, and a cross-origin `fetch` that sets one is preflighted, which this host answers without
CORS — so the header proves the dashboard's own origin. A header rather than an antiforgery token
because it needs no token endpoint and no state, and the cookie is `SameSite=Strict` besides.
Answers `200 { "id", "ref", "archivedAt": "…" | null, "changed": true }`; 404 for an unknown id;
400 when the id is not a project. Journals `archived` / `unarchived` with the operator's name, role
`human`.

### `GET|POST /api/projects/{id}/members` · `DELETE /api/projects/{id}/members/{user}` (outside v1)

A project's members (doc 02 §12b, doc 08 §4 "Projects"), for the dashboard's sharing. **Cookie only**
— a bearer token gets 401 — in the cookie's workspace and no other (C62); writes carry the
`X-Workman-Write` guard. Allowed to a member of the project and to an admin of the workspace (a
system administrator is one of every workspace). **Anyone else gets the same `404 {error}` as an id
that is no project** — a member of the workspace who is not in the project, a user of another
workspace — so a private project's existence is not revealed. An admin manages the members of a project
they are not in, and still reads none of its work (rule 8).

| Route | Answers |
|---|---|
| `GET /api/projects/{id}/members` | `200 { projectId, ref, everyone, members: [{ userId, name, addedAt, addedBy, disabledAt }], candidates: [{ userId, name, disabledAt }] }` — `candidates` are the workspace's members not in the project, `everyone` is true when there are none; both by name |
| `POST /api/projects/{id}/members` `{userId}` · `{all: true}` | `200` the same shape, after adding one member of the workspace, or every one not yet in; `400` for neither or both; `404` when the user is not a member of the workspace. Adding someone already in is `200`, unchanged |
| `DELETE /api/projects/{id}/members/{user}` | `204`; `404` when the user is not a member of the project; `409` removing the last member |

Each change journals `member_added` / `member_removed` on the project with the users' names, role
`human`. Removing a user from the workspace (`DELETE /api/admin/tenants/{id}/members/{user}`) is
`409` too while they are the last member of one of its projects, and names them.

### `POST /api/sessions/{id}/release` (outside v1)

The Sessions page's Release (doc 11 "Releasing a name"): frees the session's name so the next mint
creates the session fresh. Cookie only and the same `X-Workman-Write` guard as archiving; a
bearer token is never evaluated here (a controller uses `POST /api/agent-sessions/{id}/release`,
doc 14 §2). Answers `200 { "sessionId", "name", "releasedAs" }`; 404 for an unknown id, and for a
session that is not the caller's (a member releases only their own, as `/api/v1/sessions` lists only
their own; an admin of the tenant or a system administrator releases any); 409 with the
refs when the session holds live claims, and 409 for a row already released. Journals
`session_name_released` with the operator's name, role `human`.

### `GET /api/session/tenants` · `POST /api/session/tenant` (outside v1)

The dashboard cookie's tenant (rule 7). **Cookie only**; a bearer token gets 401. `GET` lists the
workspaces the signed-in user may enter — their memberships in the order granted, then, for a system
administrator, every other workspace, oldest first:
```jsonc
[{ "id": "uuid", "slug": "default", "role": "admin" | "member" | "system-admin", "current": true }]
```
`POST {"id": "uuid"}`, with the same `X-Workman-Write` guard as archiving, re-issues the cookie in
that workspace: `204`, or `403 {error}` unless the user is a member of it or a system administrator (an
id that is no workspace is the same 403). A sign-in lands in the user's first membership — a system
administrator with none, in the oldest workspace — and a user with no membership cannot sign in (`403
{error}`). A user whose membership of the cookie's tenant is removed is signed out on their next request
(`401`). The sidebar's workspace switcher calls it (doc 13).

### `GET /api/session/me` (outside v1)

Cookie only. `200 { "id", "name", "systemAdmin": bool, "administers": bool }` — `administers` is
true for a system administrator and for an admin of any workspace. It decides only what the sidebar
offers (the Admin link); the admin API judges every call itself.

### `POST /api/session/password` (outside v1)

Cookie only, with the `X-Workman-Write` guard, rate-limited like sign-in (5 a minute per client, its
own window). `{ "current", "next" }`: `204` when `current` is the user's password, the cookie
re-issued with the user's new security stamp; a bare `401`, as sign-in gives, when it is not (the
dashboard tells it from a lapsed session by asking `GET /api/session`); `400 {error}` for a `next`
under 12 characters. The user's other cookies are signed out at their next request (doc 08 §4
"Passwords"); OAuth tokens and minted sessions are not.

### `GET /api/session/apps` · `POST /api/session/apps/{id}/revoke` (outside v1)

Cookie only: a bearer token, `wss_` or OAuth, gets 401, as on `/api/session/password`. The cookie's user's valid OAuth approvals in the
cookie's tenant, never another user's or another tenant's (m65). `GET` answers `200 { "asOf", "apps": [{ "id",
"clientId", "name", "scopes", "createdAt", "lastUsedAt", "sessions" }] }`, most recently used first: `name` is the
client's display name, else its client id; `lastUsedAt` is when the newest token under the approval was issued (a
sign-in or a refresh), or null; `sessions` counts the live `wss_` sessions minted with its tokens. No token or
secret is ever in it.

`POST …/revoke` carries the `X-Workman-Write` guard. It revokes the approval and every token under it — the same
method a client's sign-out at `/connect/revoke` runs — then each live session minted under it, as the user, which
releases their claims (doc 11). `200 { "tokensRevoked", "sessionsRevoked" }`. An id that is not one of the
caller's valid approvals in this tenant — another user's, another tenant's, unknown or already revoked — is
`404 {error}`, never 403, and nothing changes.

### `/api/admin/*` (outside v1)

The Admin page's API (doc 08 §4 "Administration"). **Cookie only** — a bearer token gets 401 — and
every write carries the `X-Workman-Write` guard. Each call is judged against the caller's rights as
the table has them on that request: a user who administers nothing gets `403 {error}` on every route;
a tenant admin gets 403 for a workspace that is not theirs (asked before whether it exists); a system
administrator gets 404 for an id that is no workspace. Errors are `{ "error": "…" }` and say what to do.

| Route | Who | Answers |
|---|---|---|
| `GET /api/admin/tenants` | admin, system admin | `[{ id, slug, createdAt, members, admins, pendingInvites, current }]` — every workspace for a system administrator, the ones they are an admin of otherwise, oldest first |
| `POST /api/admin/tenants` `{slug}` | system admin | `201` the same shape; `400` for a slug unlike `default` (lowercase letters and digits, words joined by single hyphens, ≤ 63); `409` when it exists |
| `GET /api/admin/tenants/{id}/members` | admin of it | `[{ userId, name, role, systemAdmin, joinedAt, disabledAt }]`, admins first |
| `PUT /api/admin/tenants/{id}/members/{user}` `{role}` | admin of it | `200 { userId, role, changed }`; `400` for a role other than `admin` / `member`; `404` when the user is not a member; `409` demoting the last admin |
| `DELETE /api/admin/tenants/{id}/members/{user}` | admin of it | `204`, and the user's project memberships there end with it; `404`; `409` removing the last admin, or the last member of one of its projects (named) |
| `GET /api/admin/tenants/{id}/invites` | admin of it | the unused, unexpired invites, newest first: `[{ id, role, createdBy, createdAt, expiresAt }]` — never a token |
| `POST /api/admin/tenants/{id}/invites` `{role}` | admin of it | `201 { id, token, url, role, tenant, expiresAt }` — the **only** answer that carries the token; `url` is `<origin>/join/<token>` |
| `DELETE /api/admin/tenants/{id}/invites/{invite}` | admin of it | `204`; `404` when that workspace has no such unused invite |
| `GET /api/admin/users` | system admin | `[{ id, name, systemAdmin, createdAt, disabledAt, tenants: [{ id, slug, role }] }]`, by name |
| `POST /api/admin/users/{id}/disable` · `/enable` | system admin | `200 { id, disabledAt }`; `404`; `409` disabling oneself |
| `POST /api/admin/users/{id}/reset-link` | system admin; an admin of every workspace the user is in, for a user who is no system admin | `201 { userId, name, token, url, expiresAt }` — the only answer that carries the token; `url` is `<origin>/reset/<token>`, valid 24 hours, replacing the user's unused older link; `403` for anyone else's user, an unknown id included; `404` an unknown id, to a system admin |

### `GET /api/invite/{token}` · `POST /api/invite/{token}/accept` (outside v1)

The invite page's two calls (doc 08 §4 "Invite links"). **No session needed**, rate-limited per
client (10 a minute, `429` with `Retry-After`). `GET` answers `200 { tenantId, tenant, role,
expiresAt, signedInAs, member }` — `signedInAs` the dashboard cookie's user, if the request carries
one, and `member` whether they already are one. `POST`, with the `X-Workman-Write` guard, takes
`{ name, password }` without a session and nothing with one: `200 { name, tenantId }` with the
cookie set in that workspace; `400 {error}` for a blank name or a password under 12 characters; `409
{error}` for a name already taken (the link stays unused). A used, revoked, expired or unknown token
is `404 {error}` on both.

### `GET /api/reset/{token}` · `POST /api/reset/{token}` (outside v1)

The reset page's two calls (doc 08 §4 "Passwords"), shaped like the invite's: no session needed,
rate-limited per client, the `POST` with the `X-Workman-Write` guard. `GET` answers `200 { name,
expiresAt }`. `POST { password }` answers `200 { name }` once the password is set — every cookie of
that user is signed out, and the browser is not signed in — or `400 {error}` for a password under 12
characters. A used, replaced, expired or unknown token is `404 {error}` on both.

### `GET|POST|DELETE /api/session/calendar` · `GET /api/calendar/{token}.ics` (outside v1)

The calendar feed (deadlines/7, doc 02 §12c): the due dates of the open items a user can see, as an iCalendar
URL a calendar app subscribes to. The app sends no header, so the URL carries a long-lived secret.

**The token** — cookie only, in the cookie's workspace; a bearer token gets 401. Writes carry the
`X-Workman-Write` guard.

| Route | Answers |
|---|---|
| `GET /api/session/calendar` | `200 { exists, createdAt }` — whether the user has a feed here, never its token |
| `POST /api/session/calendar` | `201 { token, url, createdAt }` — the **only** answer that carries the token; `url` is `<origin>/api/calendar/<token>.ics`. A new token replaces the user's old one, whose URL then answers 404. `403 {error}` for a user who is not a member of the workspace (a visiting system administrator) |
| `DELETE /api/session/calendar` | `204` once revoked; `404 {error}` when the user has none |

Only the token's SHA-256 is stored. One feed per user per workspace; removing the user from the workspace deletes it.

**The feed** — `GET /api/calendar/{token}.ics`, no session, `200` with `Content-Type: text/calendar;
charset=utf-8` and `Cache-Control: no-store`. It reads **as the token's user**, at request time, through the same
tenant/user path as a cookie request (doc 02 §15b). A project the user cannot see has no event in it, and a project
they leave drops out on the next poll. An unknown, replaced or revoked token, a disabled user, and a user no longer in
the workspace all get the same bare `404`, with no body.

One `VEVENT` per item with a `due` whose status is `open`, `ready`, `in_progress`, `blocked` or `review`, soonest first,
leaving out the items of an archived project (doc 02 "Archived projects"), as every default list does:

| Property | Value |
|---|---|
| `UID` | `<item id>@<host of the public origin>`, stable for the item |
| `DTSTART` | a date-only due: `DTSTART;VALUE=DATE:YYYYMMDD` with `DTEND;VALUE=DATE` the next day, an all-day event (the day in the workspace's time zone, which is how the day is stored). An instant: `DTSTART:YYYYMMDDTHHMMSSZ` in UTC, which the app shows in its own zone |
| `SUMMARY` | `<qualifiedRef> <title>` (rule 2's callable ref, as the user sees the workspace) |
| `URL` | the item's `/r/` link, over the public origin `work_brief`'s `web` lines use |
| `DESCRIPTION` | the status, as rule 6 spells it |
| `DTSTAMP` | the request time |

The calendar carries `X-WR-CALNAME: Workman <workspace slug>` and `X-WR-TIMEZONE: <workspace zone>`. The text follows
RFC 5545: CRLF line ends, lines folded at 75 octets (never inside a UTF-8 character), and `\`, `;`, `,` and newlines
escaped in text values.

**The URL is the secret, so it is never logged.** The handler writes no log line, refusals have no body, only the
token's hash reaches a query, and the 401 challenge line names this route as `/api/calendar/{token}.ics`, the placeholder and not the value. At the shipped log
levels (`appsettings.json`: `Microsoft.AspNetCore` at `Warning`) nothing names the path. Two settings do: `Information`
on `Microsoft.AspNetCore.Hosting` writes the request line, and `Debug` on the auth handlers writes lines inside the
request's scope, whose `RequestPath` a provider that prints scopes shows. Turn neither on in production. **A reverse
proxy's access log sees the full URL**, token included, like any URL with a secret in it: keep that log private, or
have the proxy leave the path of `/api/calendar/` out of it. Anyone with the URL reads the feed until its user
replaces or revokes it.

## Rules

1. **URLs take ids, never refs.** `/api/v1/items/{id}`. A ref is a label, not an address: the live data
   has `autowork/backlog` (a run) and `m0/backlog` (a phase), and the pre-v1 `/api/runs/backlog/tree`
   404'd on exactly that. A ref a human typed becomes an id through `GET /api/v1/resolve?ref=`.
2. **Every item, wherever it appears, is an `ItemRef`:**
   `{ id, ref, qualifiedRef, kind, title, status, fullRef }`. `qualifiedRef` is always present: equal to `ref`
   when the ref is unique in the workspace, otherwise `run/ref` (the same rule the MCP text uses) —
   and when `run/ref` is itself shared (two projects with a run of the same name), the shortest
   project-qualified form that resolves to it alone, `project/ref` or `project/run/ref`.
   It is the callable form (`BoardQueries.CallableRefAsync`): passed to `work_get` / `work_brief` it
   resolves to that item alone. `fullRef` (added later, additive) is the full path
   `project/run/ref` — a run's is `project/run`, a project's is its ref, an item outside any
   project keeps its `qualifiedRef` — and resolves the same way. It stays unambiguous as runs are
   added, which the shortest form does not. The dashboard's copy buttons copy exactly this field
   and never compose a ref of their own.
3. **Instants are ISO-8601 with offset.** No "seconds remaining". Every response body carries `asOf`
   (server clock) and `seq` (the newest journal seq the response reflects), so a client can tell
   whether an SSE frame is already reflected.
4. **Additive only after freeze.** New fields and endpoints may appear; nothing is renamed or removed
   without `/api/v2`. Clients ignore unknown fields. Every response carries the header
   `X-Workman-Api: 1`.
5. **Auth — any of:** the dashboard cookie; `Authorization: Bearer <token>` with a minted `wss_`
   session token of any role; or an **OAuth access token for the
   resource `<origin>/api`** with scope `workman.read`. Foreman signs in with OAuth only (below).

   **OAuth on `/api`** (foreman-oauth). `/api` is a second protected resource beside `/mcp`
   (RFC 8707), with its own audience: a token for `<origin>/mcp` is `401` here, and a token for
   `<origin>/api` is `401` on `/mcp`. Authorize refuses a request naming both resources
   (`invalid_target`); ask for one. Its metadata is
   `GET /.well-known/oauth-protected-resource/api` → `{resource: "<origin>/api",
   authorization_servers: ["<origin>/"], scopes_supported: ["workman.read", "workman.sessions",
   "offline_access"]}`, and an unauthenticated request to `/api/v1/*`, `/api/stream` or
   `/api/agent-sessions` is the usual `401` with an empty body plus
   `WWW-Authenticate: Bearer resource_metadata="<origin>/.well-known/oauth-protected-resource/api"`
   (a wrong `wss_` token still gets the bare `401`). Scopes: `workman.read` for
   `GET /api/v1/*` and `/api/stream`, `workman.sessions` for the agent-session group (doc 14 §2).
   The 1.x scope names `workstate.read` and `workstate.sessions` are refused (`invalid_scope`) since server 2.1;
   a valid `/api` token without the route's scope is `403`. The scopes bind the OAuth principal only:
   the cookie and `wss_` tokens need no scope. The user behind the token is the
   signed-in dashboard user, in the one tenant they approved it in (doc 08 §4), mapped to the
   controller role as on `/mcp`. Registration is a client-ID
   metadata document (an https `client_id`; Foreman's) or DCR (`POST /connect/register`, for
   development), public clients with PKCE S256, loopback callbacks on any port (RFC 8252 §7.3: a
   requested `http` loopback `redirect_uri` is admitted when a registered callback matches it in
   scheme, host, path and query — the registered port, or none, is ignored; `localhost` and
   `127.0.0.1` are different hosts; every other callback is exact, and the token request must name
   the `redirect_uri` the code was issued to, port included); the
   refresh token lives 30 days. Revoking the **refresh** token at `/connect/revoke` revokes the whole
   authorization (sign-out); revoking an access token revokes only that token.
6. **Enums are lower_snake strings.** `status` is exactly `ItemStatus`:
   `open|ready|in_progress|blocked|review|done|cancelled|superseded`. There is no `deferred`: a deferral
   is `done` with resolution `obsolete` plus a `derived_from` follow-up elsewhere.
   `resolution` is exactly `ItemResolution`:
   `accepted|reworked|replanned|escalated|skipped|wontfix|duplicate|obsolete`. A forced close is not a
   resolution; it is the `forced` flag (from the `forced_transition` record).
7. **The tenant.** Every request acts in one workspace, its credential's (doc 08 §4): the cookie's
   current tenant, a `wss_` token's session's, an OAuth token's (its `workman:tenant` claim, else its
   user's only membership). No header or query
   parameter selects it. Everything a response names is in it: an id from another workspace is 404
   like a typo, `/resolve` and `/search` look nowhere else, and `/api/stream` carries only its events.
   A credential with no tenant — an OAuth token whose user is a member of several workspaces, or of
   none — is `403 {"error": "…"}`, the error saying what to do.
8. **The project.** Within its tenant, a request whose credential names a user sees the projects that
   user is a member of, and the workspace's projects no one has joined yet (doc 02 §15b, doc 08 §4); a
   `wss_` session whose row names no user (doc 02 §12a) sees every project of its workspace. To a user who is not a
   member, a project's items, runs and events do not exist, and the answer is the one a typo gets: an id
   of theirs is `404` with the unknown id's body, `/overview` and `/inbox` leave the project out,
   `/resolve` and `/search` find nothing in it, `/journal` without a scope leaves its events out, and
   `/api/stream` does not send them — read per event, so a member added sees the next one on a stream
   already open. Never `403`: a private project's existence is not revealed.

## Shared shapes

```jsonc
ItemRef = { "id": "uuid", "ref": "2.3", "qualifiedRef": "m1/2.3", "kind": "task", "title": "…", "status": "done",
           "fullRef": "workman/m1/2.3" }
Rollup  = { "total": 14, "done": 10, "inProgress": 1, "review": 0, "blocked": 0, "open": 3,
            "cancelled": 0, "superseded": 0,
            "findingsOpen": 1,                     // unclosed findings below, never in total
            "notCounted": { "waits": 17, "findings": 1 } }  // mcp-fit/5: open waits and findings below, outside total
          // leaves only: task, followup, subtask, spike, question, incident,
          // plus a phase or feature that has no children (an empty container is one item of work)
          // total = every counted item below, cancelled and superseded included (the sum of the seven counts);
          // the MCP text's "n/m done" denominator is total − cancelled − superseded
Session = { "id": "uuid", "name": "aw-m1", "role": "worker", "externalRole": "repo" | null,
            "origin": "foreman/orion/Orion" | null, "launchedBy": "skills-5d" | null,
            "claudeSessionId": "…" | null, "cwd": "…" | null, "tree": "…" | null,
            "client": "claude-code 2.x" | null, "firstSeenAt": "…", "lastSeenAt": "…" }
          // doc 11: a session exists when minted, or named by X-Workman-Agent or work_session;
          // unnamed calls carry "session": null and are identified by actor/role alone
Claim   = { "item": ItemRef, "run": ItemRef, "session": Session | null, "agent": "controller",  // agent = legacy label
            "role": "worker", "tree": "P:/…/m1-tool-args" | null, "acquiredAt": "…", "heartbeatAt": "…",
            "expiresAt": "…", "expired": false,
            "heldBySession": "aw-m4-2b" | null, "claimedBy": "ctl-a" | null }
          // heldBySession: the holding session's name (claim.session_id → agent_session.name), so a
          // client shows "aw-m4-2b · controller" without reaching into session; null for a claim
          // taken without a session (an OAuth caller that named none), shown by role alone.
          // Every Claim carries it: overview workingNow, board rows, the item page, /sessions.
          // claimedBy: who claimed it for the holding session (work_status for_session, doc 11), else null.
JournalEvent = { "seq": 1, "at": "…", "item": ItemRef | null, "run": ItemRef | null, "session": Session | null,
                 "actor": "controller", "role": "controller", "kind": "…", "summary": "…", "payload": { },
                 "count": 3 }                  // on a "refused" event only: identical refusals counted on it (doc 16 §4)
```

**Dates** (deadlines/6, additive) — every board row and the item page carry an item's dates (doc 02 §3 "Dates"):
```jsonc
"due": "2026-11-20" | "2026-11-20T16:00:00Z" | null,       // as written: a day (that whole day in the workspace's
"notBefore": "2026-11-18" | "2026-11-18T08:00:00Z" | null, //   zone) or an instant, always in UTC; never converted
"late": false,                                             // closed as done after its due had passed
"slips": 0                                                 // times the due was moved later (dates_changed events)
```
An item that never carried a date reads `null`, `null`, `false`, `0`, and every other field keeps its meaning. `late` and
`slips` are work_get's (`BoardQueries.DatesAsync`), read at request time in the workspace's current zone.

## Endpoints

### `GET /api/v1/overview`
Everything a human needs on landing, in one call.
```jsonc
{ "asOf": "…", "seq": 1234,
  "projects": [{
    "item": ItemRef, "rollup": Rollup,
    "repos": [{ "kind": "remote" | "root", "key": "github.com/getsupraman/workman" }],   // doc 02 project_repo; may be []
    "archivedAt": "…" | null,        // doc 02; archived projects are listed, the client hides them
    "lastActivityAt": "…" | null,    // newest journal event in the project's subtree, refusals left out; null = none yet
    "openRuns": 2,                   // runs not done, cancelled or superseded
    "sharing": { "members": 2, "you": true, "names": ["ana", "ben"] },   // added for sharing, additive
    "runs": [{ "item": ItemRef, "rollup": Rollup, "branch": "feat/x" | null, "worktree": "P:/…" | null,
               "activeClaims": 1, "lastEventAt": "…", "inboxCount": 2,
               "lastVerification": { "passed": true, "at": "…", "confirmed": false } | null }]
  }],                           // newest lastActivityAt first, then ref
  "workingNow": [Claim],        // live and expired-unreleased claims, newest first
  "inboxCount": 3,
  "honesty": { "doneUnverified": 0, "forced": 0, "ungated": 0, "followupsOpen": 4, "confirmed": 1,
               "substitute": 0, "inherited": 0 } }
```

`sharing` (added for the dashboard's sharing marker, additive) is who shares the project (doc 02 §12b):
`members` its member count, `0` when no one has joined it and so it is open to the whole workspace; `you`
whether the caller is one of them — false for such a project, and always false for a caller
with no user; `names` the members by name (case-insensitive order), so the marker names them
without a call per project. Read in one statement under the caller's own tenant transaction, so it says
nothing about a project rule 8 leaves out — the response does not list one, and its member rows are not read.

`honesty` sums over the projects what `work_audit` counts for each. `confirmed` (mcp-fit/4, additive) counts items
closed on a person's confirmation and on no orchestrator run: they are in neither `doneUnverified` nor any verified
count, and a forced close is never one. `substitute` and `inherited` (ops-feedback/3, additive) count items closed
on a substitute check or on another item's verification and on no planned run — `work_audit`'s `done-substitute` and
`done-inherited`: never a planned pass, never in `doneUnverified` or `confirmed`. Each of its counts, like each inbox source
(`/inbox` below), is read once for every project through the query the one-scope MCP call runs with one id, so the
overview issues the same number of SQL commands for 2 projects as for 14.

### `GET /api/v1/runs/{id}/board`
The run as one flat list, **pre-order by seq, stable** (a parent precedes its children; siblings in
seq order). The client rebuilds the tree from `parentId`/`depth`/`hasChildren`.
```jsonc
{ "asOf": "…", "seq": 1234,
  "run": ItemRef, "project": ItemRef, "intent": "…", "branch": "…" | null, "worktree": "…" | null,
  "rollup": Rollup,
  "rows": [{
    "item": ItemRef, "parentId": "uuid", "depth": 1, "seq": "1.5", "hasChildren": false,
    "resolution": "accepted" | null, "priority": 0, "severity": "blocker" | null,
    "criteria": { "checked": 3, "total": 4 },
    "rollup": Rollup | null,                  // containers only
    "claim": Claim | null,
    "commit": "a439808" | null,               // latest commit artifact
    "verification": { "passed": true, "runBy": "orchestrator", "at": "…",
                      "confirmedBy": "Dana" | null,            // latest; confirmedBy: a person's word, not a run
                      "basis": "planned" } | null,             // planned|substitute|confirmed|inherited (additive)
    "blockedBy": [ItemRef],                   // open blockers only
    "flags": ["disagrees","done_unverified","confirmed","forced","stale_claim","unconsumed_notes"],
                                              // confirmed: done on a person's confirmation, never also done_unverified
                                              // substitute, inherited (in its place): done on that basis, no planned run
    "openedAt": "…", "startedAt": "…" | null, "closedAt": "…" | null,
    "due": "…" | null, "notBefore": "…" | null, "late": false, "slips": 0,   // Dates, additive
    "verifyManual": false }] }                // mcp-fit/4, additive
```

### `GET /api/v1/boards?runs={id},{id},…` (runs optional; added for the dashboard, additive)
Many runs' boards in one read, each exactly the `/runs/{id}/board` body for that run; `asOf` and `seq` are
read once and are the same on every board. Without `runs`: every run of every unarchived project the caller
can see, in the overview's order. With it: those runs, in the order given — an archived project's run
included — and an id that is unknown, not a run, or in a project rule 8 hides is left out, not a 404. More
than 200 ids, or one that is not a uuid, is a 400.
```jsonc
{ "asOf": "…", "seq": 1234, "boards": [Board] }
```
All the boards are read in one query, so the number of SQL commands does not grow with the runs.

### `GET /api/v1/bars?runs={id},{id},…` (runs optional; added for the dashboard, additive)
What the sidebar's and the overview's run bars draw, without the boards behind them: the runs `/boards`
would return for the same `runs` (same order, same visibility, same 400s), each with its counted leaves, the
first row holding a claim, and its close. A fixed number of SQL commands for any number of runs, so a live
frame for one run re-reads only that run. The server sends each leaf's state *inputs*, never a colour: the
dashboard's `state()` stays the one place a colour comes from.
```jsonc
{ "asOf": "…", "seq": 1234,
  "runs": [{
    "run": "uuid",
    "closedAt": "…" | null,                     // the run's own; the board's rows[0].closedAt
    "holder": { "item": ItemRef, "session": "aw-12" | null, "role": "worker" } | null,
                                                // first row in pre-order with a claim (a lapsed one included)
    "leaves": [{                                // counted items in pre-order, gone ones included
      "id": "uuid", "qualifiedRef": "m5/1.2", "title": "…", "kind": "task",
      "status": "done", "resolution": "accepted" | null,
      "claimExpired": false,                    // the held claim has lapsed
      "proof": true,                            // latest verification passed, not run by the worker, not a confirmation
      "waitingOn": ["m5/1.4"],                  // qualified refs of the open items blocking it
      "confirmed": false,                       // latest evidence is a person's confirmation (mcp-fit/4, additive)
      "deviation": "substitute" | "inherited" | null }] }] }   // latest evidence passed on that basis (additive);
                                                               // proof is false then: it is not a planned pass
```
A leaf is what the Rollup counts: a leaf kind, or a phase or feature with nothing below it.

### `GET /api/v1/items/{id}`
A unit page: what was asked, what the agent **reported**, what was **verified**.
```jsonc
{ "asOf": "…", "seq": 1234,
  "item": ItemRef, "path": [ItemRef],          // project → … → parent
  "intent": "…", "verifyCmd": "…" | null, "riskTags": [], "priority": 0, "severity": null, "source": null,
  "resolution": null, "closedBy": null, "openedAt": "…", "startedAt": "…" | null, "closedAt": null,
  "criteria": [{ "id": "c1", "text": "…", "checked": true, "evidence": "…" | null, "checkedAt": "…" | null }],
  "claim": Claim | null,
  "reports": [{                                // work_report: what the agent SAID
    "attempt": 1, "session": Session | null, "agent": "…", "startedAt": "…", "endedAt": "…" | null,
    "status": "done", "files": ["…"], "verify": "…", "redCheck": "…", "deviations": "…", "risks": "…",
    "notDone": "…", "at": "…" }],
  "verifications": [{                          // work_verify: what was PROVEN
    "command": "…", "resultLine": "Passed! 308", "passed": true, "counts": { } | null,
    "runBy": "orchestrator", "session": Session | null, "redCheck": "…" | null, "at": "…",
    "confirmedBy": "Dana" | null, "quote": "…" | null,      // a confirmation by a person (mcp-fit/4, additive):
                                               // runBy human, passed, no command; never a passed run
    "basis": "planned", "reason": "…" | null,  // ops-feedback/3, additive: planned|substitute|confirmed|inherited
    "inheritedFrom": "m5/1.2" | null }],       // an inherited row's source, as a qualified ref
  "artifacts": [{ "kind": "commit", "value": "a439808", "at": "…" }],
  "children": [{ "item": ItemRef, "criteria": { "checked": 1, "total": 2 } }],
  "findings": [{ "item": ItemRef, "severity": "blocker", "source": "review" }],   // against this item
  "notes": [{ "id": "…", "kind": "decision", "body": "…", "from": ItemRef | null, "to": ItemRef | null,
              "consumedAt": null, "createdAt": "…", "session": Session | null }],
  "links": { "out": [{ "type": "blocks", "item": ItemRef }], "in": [{ "type": "blocks", "item": ItemRef }] },
  "assumptions": [{ "ref": "A1", "text": "…", "status": "open", "revisitWhen": ItemRef | null }],
  "events": [JournalEvent],                    // newest 50 for this item, ascending
  "eventsHasMore": true,
  "due": "…" | null, "notBefore": "…" | null, "late": false, "slips": 0,   // Dates, additive
  "verifyManual": false }                      // the check is a person's (mcp-fit/4, additive)
```

### `GET /api/v1/items/{id}/brief?for=resume|worker|gate`
`text/plain`: the verbatim `work_brief` an agent would read. A secondary tab, not the main view.
`gate` renders `work_brief(for:"gate")` — on anything but a phase, its refusal text — and any other
`for=` is a 400 naming the three.

### `GET /api/v1/items/{id}/conventions`
`text/plain`: every rule active in the item's scope, unclipped, red lines first: what
`read work://workspace/conventions` returns for that item. The brief's BINDING block prints at most five; the
Brief tab turns its `+n more — read work://workspace/conventions` line into a link that loads this. An id
outside the workspace is a 404.

### `GET /api/v1/inbox?project={id}` (project optional)
Everything waiting on a **human**, newest first.
```jsonc
{ "asOf": "…", "seq": 1234,
  "groups": { "decide": 2, "waiting": 3, "blockedUndated": 1, "housekeeping": 4 },   // mcp-fit/7: rows per group
  "rows": [{
    "key": "blocked:uuid",           // stable: kind + ":" + item id; a client may remember dismissals by it
    "kind": "blocked|blocker_finding|question|wait|expired_claim|assumption_due|overdue|done_unverified|stale_in_progress|unconsumed_note",
    "item": ItemRef, "run": ItemRef, "what": "…", "since": "…",
    "call": "work_status(ref:\"ws/12\", to:\"in_progress\")",       // the resolving MCP call, qualified
    "audience": "human|controller",  // human: question, blocked, overdue, wait; every other kind: controller
    "group": "decide|waiting|blocked-undated|housekeeping",   // mcp-fit/7, additive: the Needs you section
    "due": "2026-11-30" | "2026-11-30T16:00:00Z" | null,      // the due the row is read by, as written
    "dueAt": "…" | null,             // that due as the instant it ends; null when there is no due
    "detail": "…" | null,            // the one fact a person needs: plain text, one line, ≤ ~200 chars
    "actor": "…" | null,             // done_unverified: closed_by; expired_claim: the claim's agent
    "tree": "…" | null,              // expired_claim: the claim's tree
    "target": ItemRef | null,        // blocker_finding: the item the finding targets
    "count": 1,                      // assumption_due: assumptions; unconsumed_note: notes; else 1
    "url": "https://…/r/proj/run/12" | null }] }   // the item's /r/ link, as a `web` line prints it
```
`what` and `call` are written for agents; a dashboard shows `item.title`, `detail`, `actor`, `tree`
and `since` instead. `detail` per kind:

| kind | detail |
|---|---|
| `question`, `wait` | the first non-empty line of the intent; null without one (the title is the question) |
| `blocked` | the `reason` of the latest transition to `blocked` |
| `blocker_finding` | `"<source> · against: <target title>"` |
| `assumption_due` | the first assumption's statement, then `" (+N more)"` when there are several |
| `overdue` | `"due <date>"`: the due as written, a day (`2026-11-19`) or an instant in UTC |
| `unconsumed_note` | the first line of the oldest unconsumed note addressed to the item; an acknowledged note (`work_note(acknowledge:…)`, mcp-fit/5) raises no row, nor the board's `unconsumed_notes` flag |
| `done_unverified`, `stale_in_progress`, `expired_claim` | null: `actor`, `tree` and `since` carry the facts |

`url` uses the same base as the MCP `web` lines (the configured public URL this request's host names,
else this request's scheme and host); it is null only when there is neither.

An item that is open and waiting on another item's `blocks` edge is **not** an inbox row: it waits on
work, not on a person. The exception is a `blocked` item that an open `wait` holds through a `blocks` edge: it waits
on someone outside the system, and is a `blocked` row in the `waiting` group whose `call` closes that wait
(`work_status(ref:"<wait>", to:"done") when its answer arrives`).

**Groups (mcp-fit/7, additive).** Every row carries a `group`, the section of Needs you it is drawn in, in this
order:

| group | rows |
|---|---|
| `decide` | open questions; `overdue` items; a `blocked` item nothing open holds that **has** a due (someone must act by then) |
| `waiting` | every open `wait` (kind `wait`, one row each), and every `blocked` item an open wait holds |
| `blocked-undated` | a `blocked` item nothing open holds, with no due |
| `housekeeping` | every `audience: controller` kind, unchanged: `done_unverified`, `blocker_finding`, `assumption_due`, `expired_claim`, `stale_in_progress`, `unconsumed_note` |

`due` and `dueAt` are the date a row is read by: a waiting row's wait's due (for a blocked item, the wait holding it
that is due first), any other row's own item's; null for housekeeping. `rows` stay newest first; a client draws the
`waiting` group by `dueAt`, soonest first, undated last. `kind`, `audience` and `key` mean what they meant.
`groups` counts the rows in each group.

**Not yet actionable.** A row of the `decide`, `waiting` or `blocked-undated` groups whose own item has a
`not_before` that has not started is left out — it is in neither `rows` nor `groups`, nor the overview's
`inboxCount`. It appears once its not_before starts.

`overdue` is one row per open item whose `due` has passed (a date-only due at the end of that day in the
workspace time zone), with `since` the instant it fell due. Only what is overdue now: an item merely due soon is
on the agenda, not in the inbox. `assumption_due` counts an open assumption whose revisit item has closed **or**
whose `revisit_at` has passed; one that meets both is counted once, and `since` is the later of the two that
happened.

Each source is the query the attention block reads for the same line, run once for every project rather than once per
project, its rows taken project by project as before: the number of SQL commands does not grow with the projects.

### `GET /api/v1/journal?scope={id}&since={seq}&before={seq}&limit=&kinds=`
Ascending by seq. `kinds` comma-separated:
`transition,verification,report,finding,note,claim,link,created,carried,refused`. `refused` is a journalled refusal
(doc 16 §4): its `payload` is `{tool, codes}` and it carries `count`, how many identical refusals it stands for.
```jsonc
{ "asOf": "…", "seq": 1234, "cursor": 1234, "hasMore": false, "events": [JournalEvent] }
```
- No `since` (or `since=0`): the newest `limit` events. `since={seq}`: the oldest `limit` events after
  it; `cursor` is the newest seq returned (the next `since`), `hasMore` says more follow.
- `before={seq}` ("load older"): the newest `limit` events with seq below it, still ascending, in one
  call; `cursor` is the oldest seq returned (the next `before`, or `before` itself when the page is
  empty) and `hasMore` says older events remain. A `before` past the newest seq is the newest page.
  Same `scope` and `kinds` filters. `since` and `before` together is a 400.

### `GET /api/v1/backlog?project={id}`
Open follow-ups in the project-level backlog run, grouped by origin (`derived_from` → origin run).
```jsonc
{ "asOf": "…", "seq": 1234, "run": ItemRef | null, "groups": [{ "origin": ItemRef | null, "items": [ItemRef] }] }
```

### `GET /api/v1/sessions?active=true&name=&claudeSessionId=`
Sessions (doc 11), most recently seen first. `active=true` limits to the last 30 minutes; `name` and
`claudeSessionId` filter to exact matches (Foreman's fleet rows join on them).
```jsonc
{ "asOf": "…", "seq": 1234, "sessions": [{ "session": Session, "claims": [Claim], "token": "none" | "live" | "revoked" | "expired" }] }
```
`token` (added for the Sessions page, additive) is the row's minted token: `none` for a session only
ever named by header, else whether it is live, revoked or expired. A released row (doc 11) is listed
under its tombstone name with `revoked`.

**Whose sessions (m62).** A session belongs to no project, so project access does not cover it; it
belongs to the user it was minted under (`agent_session.user_id`). A **member** sees only their own
sessions. A **tenant admin** or a **system administrator** sees every session of the tenant (the
Sessions page releases stuck names with it), and so does a credential with **no user** (a `wss_`
session whose row names none). The rule reads the principal only, like the tenant (rule 7). `claudeSessionId=` and
`name=` filter within what the caller sees, so Foreman, calling with the OAuth token of the user who
minted its sessions, still finds its own. Each session's `claims` follow project access as every claim
does: a claim on an item of a project the caller may not see is not listed.

### `GET /api/v1/resolve?ref=backlog`
`{ "asOf": "…", "seq": 1234, "matches": [ItemRef] }` — zero, one or many; the client decides.

### `GET /api/v1/search?q=&limit=`
The dashboard's find (doc 13 "The command palette"), over items only. `limit` defaults to 20, at
most 50. Hits come in three stages, and an item appears once, at its first: **`ref`** — `q` resolves
to it by `/resolve`'s rule (`spa-blank-page-seam`, `m/12`, `project/run/ref`; every match of an
ambiguous ref); **`prefix`** — its ref starts with `q`, ignoring case, taken literally (`%` and `_`
are not wildcards), shortest ref first; **`text`** — full text over ref, title and intent, best rank
first. Only the request's workspace. 400 when `q` is missing or blank.
```jsonc
{ "asOf": "…", "seq": 1234,
  "hits": [{ "item": ItemRef, "run": ItemRef | null, "project": ItemRef | null,
             "match": "ref" | "prefix" | "text", "snippet": "…" | null }] }
```
`run` and `project` are the nearest run and project at or above the item (a run's `run` is
itself, a project's `project` is itself), so a client links and labels a hit without another read.
`snippet` is plain text — the matching fragment of the intent, else the title — on a `text` hit only.

### `GET /api/v1/prompts?scope={id}`
Since server 2.0.0. The prompt actions that apply to one project, run or item (doc 13 "The prompt catalogue"), in the
catalogue's fixed order; an action that does not apply is absent. Each `text` is the whole prompt a
fresh session is started with — never shortened. `count` is `null` for an action without one.
Read-only like every v1 route: it neither sweeps lapsed claims nor consumes notes (unlike `/brief`).
400 without `scope`, 404 for an unknown id.
```jsonc
{ "asOf": "…", "seq": 1234, "scope": ItemRef,
  "prompts": [{ "key": "cleanup", "label": "Clean up", "count": 7,
                "text": "Clean up and reorganize Workman project `…` …" }] }
```

### `GET /api/v1/prompts?scopes={id},{id},…` (added for the dashboard, additive)
Many scopes' prompt actions in one read: each id's `scope` and `prompts` exactly as `?scope=` returns them, in the order
given. An id that is unknown, in another workspace or in a project rule 8 hides is left out, not a 404. At most 200 ids;
more, a malformed id, or `scope` and `scopes` together is a `400 {error}`. An empty list returns no scopes.

Every fact the catalogue reads (the project's runs and backlog, archive, callable refs, rules, leaf statuses and the
housekeeping count) is read once for all the scopes, so the read issues the same number of SQL commands for 2 projects
as for 14. `?scope=` is this read with one id. The Overview reads its project cards' prompts here, one request per load
(one per 200 cards) instead of one per card.
```jsonc
{ "asOf": "…", "seq": 1234,
  "scopes": [{ "scope": ItemRef, "prompts": [Prompt] }] }   // Prompt as in ?scope=
```

### `GET /api/v1/agenda?until=&since=&scope={id}` (deadlines/6, additive)
`work_agenda` as JSON: the same query (`BoardQueries.AgendaAsync`) and the same three lists, judged as of the server's
clock (`asOf`). Read-only like every v1 route.

- `until` (required): a day `YYYY-MM-DD`, read as the end of that day in the workspace's zone, or an ISO date-time with
  an offset, an instant. `since` (optional, same forms): a day reads as its start; none means the start of today in
  the workspace's zone. A missing or unreadable date, or a date-time without an offset, is a `400 {error}` naming both
  forms.
- `scope` (optional): an item **id** (rule 1) — a project, run, phase or any item; the lists cover its subtree, itself
  included. An id that is unknown or in a project rule 8 hides is the usual `404`. Without `scope`: every unarchived
  project the caller can see (rule 8), each read as its own scope and the lists merged — overdue and due by due end,
  actionable by when it became so.

```jsonc
{ "asOf": "…", "seq": 1234,
  "zone": "Europe/Rome",                 // the workspace's zone (IANA)
  "until": "2026-11-22T23:00:00+00:00",  // the instants the window was read as
  "since": "2026-11-19T23:00:00+00:00",
  "scope": ItemRef | null,               // null without scope
  "overdue":    [AgendaRow],             // open, due already passed, soonest first
  "due":        [AgendaRow],             // open, due after asOf and by until
  "actionable": [AgendaRow] }            // ready now (open|ready, no unfinished blocker or open child, not_before
                                         //   reached) and became so at or after since
AgendaRow = { "item": ItemRef, "status": "open", "due": "2026-11-20" | "…Z" | null, "notBefore": "…" | null,
              "dueEnd": "…" | null,      // the instant the due is read as in the zone
              "readySince": "…" | null,  // latest of not_before, the last blocker's close, and opened
              "holder": "aw-m1" | null,  // a live claim's session name, else its agent label
              "blockers": [ItemRef] }    // unfinished `blocks` blockers
```
The lists are not capped (the MCP text shows 20 per list). An item can be in `overdue` or `due` and in `actionable`.

### `GET /api/v1/calendar?from=&to=&scope={id}` (account-calendar/3, additive)
Every dated item in a range of days, **open and done alike**, for a calendar that looks back as well as ahead
(`/agenda` only looks forward and lists open work). Read-only like every v1 route; `holder` is judged as of the
server's clock (`asOf`).

- `from`, `to` (both required): a day `YYYY-MM-DD` — `from` read as the start of that day, `to` as its end, both in the
  workspace's zone — or an ISO date-time with an offset, an instant. A missing or unreadable date, or a date-time
  without an offset, is a `400 {error}` naming both forms; a `to` that begins before `from` is a `400`; a range longer
  than **100 days** (from the start of `from` to the end of `to`) is a `400` naming the limit — ask in pieces.
- `scope` (optional): an item **id** (rule 1); the list covers its subtree, itself included. An id that is unknown or in
  a project rule 8 hides is the usual `404`. Without `scope`: every project the caller can see (rule 8).
- An item is in the range when its due or its not_before falls in it, read in the workspace's zone: a **day** when it
  is one of the range's days there (so a day item shows on a range whose instants touch its day), an **instant** when
  it lies in `[from, to]` (a day `to` ends at the next midnight, which belongs to the next day). A due at 23:30 UTC is
  the next day in `Europe/Rome`, and is listed there.
- Statuses: open, ready, in progress, blocked, review and **done**. Cancelled and superseded items are left out — they
  did not happen, and a calendar does not show them. An **archived** project's items are left out too, even with its
  id as `scope` (the list is then empty).
- Order: by the earlier of `dueEnd` and `notBeforeStart`, then by seq. Not capped beyond the 100-day range.

```jsonc
{ "asOf": "…", "seq": 1234,
  "zone": "Europe/Rome",                 // the workspace's zone (IANA)
  "from": "2026-11-19T23:00:00+00:00",   // the instants the range was read as
  "to":   "2026-11-20T23:00:00+00:00",
  "scope": ItemRef | null,               // null without scope
  "items": [CalendarRow] }
CalendarRow = { "item": ItemRef, "kind": "task", "status": "done",
                "due": "2026-11-20" | "…Z" | null, "notBefore": "…" | null,   // as written (Dates)
                "dueEnd": "…" | null,          // the instant the due is read as in the zone
                "notBeforeStart": "…" | null,  // the instant the not_before is read as
                "late": false,                 // done at or after its due end (the Dates `late`); an open item
                                               //   past due is dueEnd < asOf, for the client to mark
                "closedAt": "…" | null,        // when it was done; null while open
                "holder": "aw-m1" | null,      // a live claim's session name, else its agent label
                "blockers": [ItemRef] }        // unfinished `blocks` blockers — an open wait shows here
```

### `GET /api/stream`
SSE, unchanged transport. An event means "re-read"; its data is
`{ "seq": 1235, "runId": "uuid" | null, "itemId": "uuid" | null, "kind": "transition" }`.
