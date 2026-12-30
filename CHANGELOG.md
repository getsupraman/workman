# Changelog

All notable changes to the Workman server and the `workman` plugin are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/). The server's version is `serverInfo.version`; the plugin's is
`plugin/.claude-plugin/plugin.json`.

## [Unreleased]

## [plugin 3.3.2] — 2026-12-30

### Changed

- **`agent_launch`'s trust refusal no longer calls the dialog's default a cause.** It dropped the note that Enter alone
  picks *No, exit*, which is claude's normal prompt; the cause it names stays the path spelling: accepting from a path
  typed in another case stores another key, which `claude --bg` never reads (anthropics/claude-code#97273).

## [3.4.1] — 2026-12-30

Server 3.4.1 and plugin 3.3.1. No migration; no upgrade step beyond starting the new image and updating the plugin.

### Fixed

- **Protected resource metadata names the issuer exactly as discovery does.** `authorization_servers` in
  `/.well-known/oauth-protected-resource/mcp` and `/api` was `<origin>`, while the discovery document's `issuer` is
  `<origin>/`. RFC 9728 lists issuer identifiers there, and RFC 8414 §3.3 lets a client use discovery only when its
  `issuer` is identical to the identifier it started from, compared as a plain string. Clients on the MCP TypeScript
  SDK 2.x therefore stopped before sign-in with *Issuer mismatch*. Both now come from one definition,
  `OAuthServer.Issuer(origin)`, the base URI OpenIddict issues as. The `issuer` itself is unchanged, so every token
  issued before keeps validating and no session has to sign in again.
- **`agent_launch` names the fix when claude does not trust the folder.** `claude --bg` in an untrusted folder exits
  with *Workspace not trusted*, and the refusal read "could not read the background id". It now names the exact
  `~/.claude.json` key claude reads (the main checkout, forward slashes, on-disk case), says to run `claude` there and
  choose *Yes*, and warns that accepting from a path typed in another case does not
  count. The minted token is still revoked.

## [3.4.0] — 2026-12-08

Server 3.4.0 and plugin 3.3.0. The store says what happened ([doc 16](docs/16-observations.md)): a lapsed lease
no longer resets a status, evidence says what it observed, refusals are journalled, every truncated list gives the
call for the rest, every naming path keeps one ref one item, and waiting is a state with a chase date.

### Upgrade

- **Back up first** (`/workman:setup` backs up the database), then start the new image. **Four migrations run on
  start**, applied in place; all are additive and existing rows are not changed except by the stated backfill.
  - `20261204090000_TypedEvidence` adds `verification.basis` (default `planned`), `reason` and `inherited_from`,
    with check constraints that a substitute has a command and a reason and an inherited row a source and a reason,
    and backfills `basis`: a row with `confirmed_by` is `confirmed`, every other `planned`.
  - `20261204120000_RefusalTally` adds `refusal_tally (event_seq, workspace_id, count, last_at)`, a tenant table;
    the journal stays append-only.
  - `20261205090000_FollowUp` adds `item.follow_up_on` (date) and `item.follow_up_at` (timestamptz), both nullable
    and stored as `due` is (a day or an instant, never both); a check that only a `blocked` item carries one; a
    partial index; the function `item_follow_up_end(item)`, which reads it in the workspace's zone; and `project`
    in the `wait` kind's `allowed_parent_kinds`. Its Down removes `project` from that list again and drops the
    function, index, checks and columns.
  - `20261208090000_TitleTrigram` adds the trigram GIN index `item_title_trgm_idx` on `item.title`, which the
    similar-title hint of `work_create` reads. Building it reads every item once; its Down drops it.
- **Behaviour change: a lapsed claim no longer resets the item's status.** The lease sweep, revoking a session and
  releasing a session's name still release the claim, but an `in_progress` item stays `in_progress`. Such an item
  is shown as *unattended* and offered as resume or take over; nothing returns it to `ready` on its own. A
  scheduled job or script that waited for lapsed items to reappear as `ready` work must read `work_next`'s RESUME
  OR TAKE OVER block (or the `unattended` flag in `/api/v1`) instead. Items already returned to `ready` before the
  upgrade still close from `ready`.
- **The API is additive.** Every new MCP parameter is optional and every `/api/v1` field is new (`unattended`,
  `unattendedSince`, `followUp`, `followUpAt`, the evidence `basis`, the `refused` journal kind and its `count`, the
  honesty strip's `substitute` and `inherited`); a call that worked on 3.3.x works unchanged, and a client that
  ignores the new fields reads as before. One field widens: `expired` on a claim is also true for a claim released
  by a revoke.
- **`tools/list` changed.** `work_verify` gains `basis`, `reason` and `by` (every profile), `work_agenda` gains
  `limit` and `after`, `work_search` gains `after`, and for orchestrators and controllers `work_status` gains
  `follow_up` and its `verify:{…}` takes `basis`, `reason` and `by`. The server instructions (below) changed too. A
  session sees both once it reconnects.
- **The attention resource pages.** `work://attention/<scope>` takes `?limit=&after=` (default and most 200); a
  longer list ends with the `More:` read for the rest. The capped attention block every tool appends is unchanged.
- **Update the plugin** to get the skills that use the new calls (`/plugin` → update `workman`, or reinstall). The
  skills still work against a 3.3.x server: every new call is marked "3.4.0 and later" beside the older route.

### Added

- **Typed evidence (doc 16 §3).** Every verification carries a basis: `planned` (the item's own `verify_cmd`, run),
  `substitute` (another command run instead, with a `reason`), `confirmed` (a person's word, as in 3.3.0) or
  `inherited` (`by:"<ref>"`: a done item's own passed verification, run after the inheriting item was created, with a
  `reason`). `work_verify(ref, …, basis, reason, by)` and the one-call `work_status(ref, "done", verify:{…, basis,
  reason, by})` take the same forms; with no basis both behave exactly as before. Substitute and inherited evidence is
  an orchestrator's or a controller's only — a worker is refused with its `work_report` route — and always needs its
  reason. Condition 2 accepts a passed verification whose basis is allowed for the item: planned and confirmed keep
  their 3.3.0 rules, the one-call close still refuses a planned run of another command, and an inherited row stands
  only while its source is done with a pass of its own. `verify_cmd` is never rewritten. Each is shown as what it
  is — `Substitute: <command> — <reason>`, `Inherited from <ref> — <reason>` — in `work_get`, the brief, `work_history`,
  `/api/v1` and the dashboard's evidence tab; `work_audit` lists `done-substitute` and `done-inherited`; board flags
  `substitute` / `inherited`; the honesty strip gains `substitute` and `inherited` counts; and neither is ever
  counted as a planned pass (`/bars` `proof` false, `deviation` set).

- **Waiting as state (doc 16 §7).** `work_status(ref, "blocked", reason:"<what it waits on>",
  follow_up:"<date or datetime>")` stores a chase date beside the reason, read in the workspace's zone exactly as
  `due` is; blocked without `follow_up` works as before, and `follow_up` on any other move is refused
  (`follow_up_not_blocked`) naming the blocked call. Leaving `blocked` by any move — a plain move, a close (the
  one-call close, a wait closed with its reason or by `work_report`), a deferral — clears it, journalled as
  `dates_changed {field:"follow_up"}`.
  - `work_get` prints `follow_up <date>` (`, chase overdue` once passed); the tree and board flag `chase <date>`;
    `/api/v1` board rows and the item page carry `followUp`.
  - `work_agenda` prints a `WAITING, BY FOLLOW-UP (N)` section after the others — an overdue chase first, then by
    date, each row `chase <date>[, overdue]` — paged like the other sections. With no chase date set it is not
    printed and the agenda reads exactly as before.
  - `work_next` prints a `WAITING  n of N blocked with a chase date under <scope>[, k overdue]` block above the
    frontier, each item with `chase <date>[, overdue] — waits on: <reason>`; absent when none has one.
  - Needs you puts a blocked item with a chase date in *waiting*, its `what` reading `blocked, waiting — chase
    <date>[, overdue]`, with `followUp` and `followUpAt`; the dashboard sorts waiting by it and shows the date on
    the card, the plan row and the item page.
  - A `wait` may sit directly under a project. Every other parent-kind rule is unchanged.

- **Refusals journalled (doc 16 §4).** A refused write still writes nothing of the change; after it rolls back, a
  `work_status`, `work_verify` or `work_update` refusal that reached an item writes one minimal `refused` event in
  its own transaction: the tool, the item, actor, role and session, and stable reason codes, one per unmet condition
  (`criteria_unchecked`, `verification_missing`, `illegal_move`, `revision_conflict`, …) — never a copy of the
  arguments. An identical refusal (same actor, item, tool and codes) within 10 minutes of the first is counted on it
  instead of adding a row. A failure to journal is logged and never changes the refusal returned. `work_history`
  prints such a row as `✗ <tool>: <codes>`, with `×N` when counted; `work_audit` adds a `refusals (N)` block, per
  reason code and per tool, outside its findings. Not in attention, the inbox or the honesty counts, and not
  activity: a project's or run's last activity (`lastActivityAt`, `lastEventAt`, the brief's "active … ago") leaves
  refusals out. `/api/v1/journal` gains the `refused` kind filter and a `count` on refused events; the dashboard's
  Activity and item Activity tab fold refusals behind a toggle.

- **Identity on every naming path (doc 16 §6).**
  - `work_create` names possible duplicates: under each created item whose title is similar (`pg_trgm`, similarity
    ≥ 0.5) to an open item's in the same project, up to three lines `similar, open: work_get(refs:["<ref>"])
    <title>`, most similar first, within 100 columns. A hint, never a refusal and never a parameter; with nothing
    similar, for a project, or against the item's own ancestors the result is unchanged. The match reads the new
    `item_title_trgm_idx`, so a large project does not compute a similarity for each of its items.
  - `work_import` and `work_move` refuse a ref whose qualified path would name two items, as `work_create` has
    since 3.3.0: an import row names the other item and a free ref (`with that row's ref:"ga4-access-2"`); a move
    to a new parent checks the item and everything under it, moves nothing, and names both items. A collision the
    rows already held is left as it was and does not refuse a move. `work_update` cannot rename, so it needs none.
  - The `web` line (`work_brief`, `work_get`), the inbox's and the calendar feed's links print a path `/r` resolves
    to that item alone: the full ref while it does, else the shortest form that does (a project-level followup
    beside a run of its name shared `acme/ga4-access` with it). A typed ambiguous path still shows its candidates.
  - Attention prints the blocker finding's target (`… against run-b/ref-guard-other-paths`) and the due-soon
    blockers, with their `work_get` call, run-qualified outside the reader's run, as its other refs already were.
    The dashboard inbox's blocker line names its target by the same ref as the row's target (`… against
    run-a/1.1: …`), no longer by a bare ref another run may share.

- **Take-over and resume are journalled.** A claim on an unattended item by another holder is `claim_taken_over`
  (payload `previous_holder`, `lapsed_at`; summary "… taken over from X by Y … (lease lapsed …)"); by the same
  holder it is `claim_resumed`. The journal's `claim` filter includes both.

### Changed

- **Leases, not facts: a lapsed claim keeps the status (behaviour change, doc 16 §2).** The lease sweep, revoking a
  session and releasing a session's name still release the claim and journal `claim_expired` / `claim_revoked` /
  `claim_session_released`, but no longer move an `in_progress` item back to `ready`: time changes leases, never
  facts. The sweep's event summary now reads "… expired — lease released, status unchanged". Such an item is
  *unattended* — derived, not stored: `in_progress` with no live claim, since its last lease lapsed, last held by
  that claim's session. Nothing returns it to `ready` on its own; an actor moves it, or a session resumes or takes
  it over. It closes from `in_progress`; items already returned to `ready` before this change still close from
  `ready` as before. No migration.
  - **Unattended items are shown as such.** `work_get`, `work_tree` and the board flag them (`unattended 2h, was
    wk-a`). `work_next` lists them in a "RESUME OR TAKE OVER" block above the ready frontier, never inside it, and
    the brief's NEXT (and the project brief's per-run next) offers the oldest as resume or take over, with its last
    holder and how long ago its lease lapsed. The dashboard's Working now and item page show them unattended, with
    the last holder; `/api/v1` claims gain `unattended` and `unattendedSince`, and `expired` is also true for a
    claim released by a revoke.
  - **Attention folds lapsed leases into one line per run.** One lapsed lease reads as before; several in a run
    read as the count and the oldest, with `work_next(scope:"<run>")`, which lists them, and the retake of the
    oldest on its tree. An unattended item is no longer repeated as a stale in-progress line.

- **One paging contract (doc 16 §5).** Agenda sections, the attention resource, `work_threads` and `work_search`
  page the same way: the default size is unchanged, `limit` goes up to 200 (more is clamped to 200), the total is
  always printed, and a truncated list prints `rows 21–40 of 168` and ends with `More: <the exact call> for rows
  41 on.` — a call that never wraps; past 100 columns its `for rows … on.` tail goes on an indented continuation.
  A list that is not truncated prints exactly what it printed before.
  - `work_agenda` gains `limit` (rows per list, default 20) and `after` (rows to skip in each list). A section
    past its limit reads `OVERDUE (rows 1–20 of 24)` instead of ending in `… 4 more`, and ends with the call for
    the next page, which pages every list alike (a list already exhausted prints `none after row 20`). A truncated
    section spanning several runs prints its count per run under the header (`by run  run-a 12 · run-b 12`).
  - `work_search` gains `after`. A truncated result's header adds `(rows 1–10 of 25)` after `, more hits exist`;
    the line under `Next:` names the total, and the last line is the call for the next page. Hits that tie on rank
    and ref are ordered by id, so pages never repeat or skip one.
  - `work_threads`' More line names `limit:` when it is not the default.
  - `work://attention/<scope>` takes `?limit=&after=` (default and most 200). A longer list prints
    `--- attention (rows 1–200 of 450) under <scope> ---` and ends with
    `More: read work://attention/<scope>?after=200 with ReadMcpResourceTool for rows 201 on.` The capped block
    every tool appends is unchanged: its `+n more — read work://attention/<scope>` line still names the read.

- **The server instructions teach the new routes** in the same 40 lines: under the loop, an unattended item is
  resumed or taken over and a wait on the outside is `blocked` with `follow_up`; the closing block names the
  evidence `basis` (`planned`, `substitute` with `reason`, `inherited` with `by` and `reason`, `confirmed`) and
  never rewriting `verify_cmd`; the attention block ends with the paging contract's `More:` line. The intro, start,
  refs, role and DO NOT lines were tightened to pay for it. See
  [docs/05-server-instructions.md](docs/05-server-instructions.md).

- **Plugin 3.3.0: the controller, orchestrate, agents and plan skills use the 3.4.0 routes**, each marked "3.4.0
  and later" beside the older one. A controller or orchestrator closes on `substitute` or `inherited` evidence with
  its reason instead of rewriting `verify_cmd` or forcing, and resumes or takes over an unattended unit instead of
  relaunching it as fresh work; a plan records a single item's wait as `blocked` with `follow_up` instead of a
  second `wait` item, and may put a `wait` directly under a project; a scheduled check pages the agenda with its
  `More:` call.

## [3.3.0] — 2026-11-21

Server 3.3.0 and plugin 3.2.0. One-call closes, confirmations by a person, claims for delegated work,
acknowledged notes and a grouped Needs you.

### Upgrade

- **Three migrations run on start**, all additive; existing rows are not changed.
  `20261121090000_HumanConfirmation` adds `item.verify_manual` (default false) and `verification.confirmed_by` /
  `quote` with their check constraints. `20261121120000_NoteAcknowledged` adds `note.acknowledged_at` /
  `acknowledged_by`, which are set together or not at all. `20261121150000_DelegatedClaims` adds
  `claim.lease_minutes` (1..480 or NULL), `claimed_by` and `claimed_by_session_id`.
- **The API is additive.** Every new MCP parameter is optional and every `/api/v1` field is new; a call that
  worked on 3.2.x works unchanged, and a dashboard or client that ignores the new fields reads as before.
- **`tools/list` changed** for every profile (`work_verify`, `work_note`, `work_history`, `work_threads`,
  `work_search`; for orchestrators and controllers also `work_status`, `work_create` and `work_update`). A session
  sees the new schemas and the new server instructions (below) once it reconnects.
- **Update the plugin** to get the skills that use the new calls (`/plugin` → update `workman`, or reinstall). The
  skills still work against a 3.2.x server: every new call is marked "3.3.0 and later" beside the older route.

### Added

- **One-call close: `work_status(to:"done")` takes `verify` and `criteria`.** `verify:{command, result_line,
  passed, red_check?}` and `criteria:[{id, checked, evidence?}]` are written through `work_verify`'s and
  `work_update`'s own code in the same transaction as the move, and the five done conditions are checked on the
  result. A refusal writes nothing and lists every unmet condition; a red run or a `command` other than the item's
  `verify_cmd` in the call refuses the close even over an older green run. With them `done` is reachable from
  `open` and `ready`; with any other move, or from a worker-role caller, they are refused. Without them nothing
  changes. The refusals that route to `work_verify`/`work_update`, the server instructions' loop and docs 01 and
  07 name the one-call form. `tools/list` changes for orchestrators (`work_status` schema).

- **A confirmation by a person, and an explicit manual marker.** `work_verify(ref, confirmed_by, quote)` — or the
  one-call close's `verify:{confirmed_by, quote}` — records a named person's words as its own kind of evidence: a
  human row that is never a passed run. It satisfies the done guard's verification condition only when the item's
  `verify_cmd` is empty or marked `verify_manual:true` (new on `work_create` and `work_update`, never inferred from
  the text); on a real command it is refused with the routes. Both fields are required, a confirmation with
  `command`, `result_line` or `passed` is refused, and a worker cannot record one. A confirmed close is not a
  `forced_transition`. It reads `Confirmed by <person>: “<quote>”` in `work_get`, the brief, `work_history`, the
  close, `/api/v1` and the dashboard's Evidence tab (its own card), and is counted on its own: `work_audit`'s
  `done-confirmed`, the overview's `honesty.confirmed` and a new strip tile, never in *closed without independent
  proof*. Question answers are unchanged. `/api/v1` gains `verifyManual`, `confirmedBy`/`quote`, the `confirmed`
  flag and bar input, additively. `tools/list` changes for every profile (`work_verify`; `work_create`,
  `work_update`, `work_status` for orchestrators).

- **Claims for delegated work.** `work_status(ref, "in_progress", lease:<minutes>, for_session:"<session>")` lets an
  orchestrator, a controller or a human claim an item for the session that works it, with a lease of up to 480
  minutes. Above 480, an unknown, released or revoked session, and a worker passing either are refused, and nothing
  is written. Without `lease` the default stays 30 minutes. The named session is the holder: Working now,
  `work_get`, `work_tree`, refusals and the expired-claim line print `wk-a (for ctl-a)`. The calls of the holder and
  of the claiming session renew it to its own lease. Releasing or revoking the named session releases the claim
  (`release_reason = 'session_released'` or `'revoked'`) and the item returns to ready; a session's own claims still
  refuse its release. The claimer can move the item out of `in_progress` at any time, and its plain `in_progress`
  takes it back. `/api/v1`'s `Claim` gains `claimedBy`, additively. `work_status`'s text was shortened to pay for the
  two parameters. `tools/list` changes for the orchestrator and controller profiles.

- **Notes can be acknowledged without being consumed.** `work_note(acknowledge:"<ref>")`, on its own, marks every
  unconsumed note addressed to that item as acknowledged. Those notes leave the attention line, the inbox's
  `unconsumed_note` row and the board's `unconsumed_notes` flag, so a reviewer can clear them without calling
  `work_brief(for:"worker")`. They are still unconsumed: the next worker brief of the item renders them and consumes
  them there. Only an orchestrator, a controller or a human can acknowledge; a worker is refused, as is
  `acknowledge` combined with `kind`, `body` or `to`. The attention line names the call as a second route. On
  `work_note`, `kind` and `body` are now optional in the schema (they are still required for a note), and its
  description was shortened to pay for the new parameter. `tools/list` changes for every profile.

- **Needs you in groups.** Every `/api/v1/inbox` row carries a `group` — `decide` (questions, overdue items, blocked
  items with a due), `waiting` (open waits, and blocked items an open wait holds), `blocked-undated` (blocked with no
  date) or `housekeeping` (every controller kind, unchanged) — with the `due` and `dueAt` it is read by, and the
  response a `groups` count per group, all additively. Open waits and the blocked items they hold are new rows
  (kind `wait`, and `blocked` with the wait's close as its `call`). A row whose `not_before` has not started is left
  out until it starts. The Needs you page shows the groups as sections with counts, decide first, waiting by due,
  housekeeping after them as before; the Overview card prints the counts. A server that sends no `group` renders as
  before.

- **A hint when a question looks answered.** An open question with a `decision` note from or to it gets the
  attention line `Q1 may be answered: decision "…" — work_status(ref:"Q1", to:"done", reason:"…")`, ranked after
  assumptions past revisit and before unconsumed notes.

- **Rollups say what they leave out.** A container's rollup in `work_tree` reads
  `130/303 done · not counted: 17 open waits, 1 open finding`. The suffix is omitted when nothing is left out,
  and it replaces the old `· N findings open`. `/api/v1`'s `Rollup` gains `notCounted {waits, findings}`,
  additively. The dashboard prints it muted beside the run header's count and in the tooltip of the overview's
  and sidebar's compact counts. The numbers themselves do not change.

- **`work_history` prints when each event happened and pages back past the newest 100.** Every row carries the
  UTC time to the minute (`2026-11-20 15:57Z`); `beforeSeq` reads the events before a seq, and while older events
  exist the page ends with `Older: work_history(beforeSeq:N)`, workspace-wide as well as under a scope.

- **`work_threads` is bounded.** A scope whose threads do not fit one page (100 rows, 16,000 characters) prints a
  count per kind with the call that reads each; a long kind pages with `limit` and `after` and a `More:` line. A
  scope that fits prints as before.

- **`work_brief` names the server release** on a `server 3.3.0` line under its header. `serverInfo.version` and the
  brief read one constant, `Workman.Core.ServerVersion`, so they cannot differ; a release now bumps that constant.

### Changed

- **No never-red warning on a manual check.** `work_audit`'s `verify-never-red` check skips items marked
  `verify_manual:true`. Nothing is inferred from the command's text; every other open item with a `verify_cmd` is
  still flagged.

- **`work_search` honours `limit` up to 200** (it stopped at 50) and says `more hits exist` when the result was
  cut.

- **The server instructions teach the new calls** in the same 40 lines: the loop ends in the one-call close, the
  closing block names `verify:{…}` and `criteria:[…]` and the only honest close on a person's word
  (`work_verify(ref, confirmed_by, quote)` on a check marked `verify_manual` or an item with no `verify_cmd`, never
  `force`), and the attention block names `work_note(acknowledge:)`. The start and deferral lines were shortened to
  pay for it. See [docs/05-server-instructions.md](docs/05-server-instructions.md).

- **Plugin 3.2.0: the controller, orchestrate and agents skills use the 3.3.0 calls.** Closing is the one-call close
  by default, with the multi-call form kept for older servers; a check only a person can make is marked
  `verify_manual` when it is planned and closes on `work_verify(ref, confirmed_by, quote)`, recorded by the
  controller or orchestrator only, never by a worker; a note read without briefing is acknowledged; and a controller
  claims a unit for the agent it launched with
  `work_status(ref, "in_progress", tree: "<the agent's worktree>", lease: <≤480>, for_session: "<agent name>")`,
  taking it back by moving it to `review` and claiming it again.

### Fixed

- **Every item is reachable by a ref again.** A followup created under a project with the name of a run under it
  could not be named at all: `work_get` refused `acme/ga4-access` as ambiguous and offered only the run. The same
  held for a project and a run sharing its name. An ambiguity refusal now offers a form for every candidate, each
  checked to resolve to it alone (`ga4-access/ga4-access` for the run, `acme/acme/ga4-access` for the followup,
  `neo/neo` for the project, `neo/neo/neo` for its run).
- **`work_create` refuses a ref whose qualified path would name two items** (an item beside a run of that name,
  a run beside a project-level item or named like its project) and names a free ref; suggested and numbered refs
  skip those names.
- **`work_audit`, the attention block and `work_history` print refs outside the reader's run run-qualified**
  (`run-b/9.1`), so "closed with force:true" and "claim … expired" say which run they mean.

## [3.2.3] — 2026-11-16

Server only (read API and dashboard). No migration; the plugin stays 3.1.0.

### Changed

- **The Overview loads faster the more projects a workspace has:** its project cards' prompt buttons (Clean up,
  Triage, …) come from one request instead of one per card, and `/api/v1/overview` and `/api/v1/inbox` no longer
  query once per project. On a seeded workspace of 14 projects, `/overview` went from 413 SQL commands to 75,
  `/inbox` from 275 to 41, and the cards' prompts from 14 requests of about 170 commands each to one request of 31.
  All three now cost the same for 2 projects as for 14. The buttons, counts, inbox rows and honesty numbers are
  unchanged.

### Added

- **`GET /api/v1/prompts?scopes={id},{id},…`**: many scopes' prompt actions in one read, each exactly what
  `?scope=` returns for it; ids the caller cannot see are left out. At most 200 ids. See
  [docs/10-read-api.md](docs/10-read-api.md).

## [3.2.2] — 2026-11-16

Server only (read API and dashboard). No migration; the plugin stays 3.1.0.

### Changed

- **The dashboard opens fast on a large workspace:** the sidebar and the Overview no longer read every run's full
  board to draw their bars; they read the new `/api/v1/bars`, and a live update re-reads only the runs it touched.
  The bars, counts, tips and the "who is on what" line look exactly as before.
- **`/api/v1/boards`, `/api/v1/overview` and `/api/v1/inbox` cost the same however many runs and items a workspace
  holds:** they no longer run a query per run or per item. On a workspace of 150 runs and 2,400 items, `/boards`
  went from about 33,000 SQL commands to 35, `/overview` from about 14,400 to 309, and `/inbox` from about 11,900 to
  203.

### Added

- **`GET /api/v1/bars`** (optional `runs=`): per run, the items its bar counts with what decides each one's
  colour, the first item someone holds a claim on, and when the run closed. A fixed number of SQL commands for any
  number of runs. See [docs/10-read-api.md](docs/10-read-api.md).

### Fixed

- **The Agenda calendar's week columns and month rows were short on a tall screen:** they now fill the panel's
  height.

## [3.2.1] — 2026-11-15

Server only (dashboard). No migration; the plugin stays 3.1.0.

### Fixed

- **The sidebar account header covered the top of the Workman logo:** it is now its own row, and only the part
  below it scrolls.
- **"Account" in the account menu read like a title:** Theme comes first; Account, Keyboard shortcuts and Sign
  out follow, each with an icon.
- **The avatar circle vanished in the dark theme** when the account button was highlighted: it now has its own
  tint and ring in both themes.

### Changed

- **Scrollbars are thin, with no track:** the sidebar, the page, the side panel, the palette and the shortcuts
  sheet keep a stable gutter, so content does not shift when a scrollbar appears.

## [3.2.0] — 2026-11-15

Server only (dashboard and one read endpoint). No migration; the plugin stays 3.1.0.

### Added

- **`GET /api/v1/calendar?from=&to=&scope=`:** every dated item whose `due` or `not_before` falls in a range of
  at most 100 days, in the workspace's time zone, done items included (`late`, `closedAt`). Cancelled,
  superseded and archived work is left out.
- **A calendar in the Agenda page:** with nothing selected, the panel shows Days, Week or Month, with ‹ Today ›.
  View and date are in the URL, and ←/→ move the period. Overdue work shows in the stop colour, waits with a
  dashed ring, done items dimmed and late ones marked. The panel opens wider (60%) and remembers its own width.
  Narrow windows get a List | Calendar switch.
- **A return bar at the top of the item panel:** `← Run · <title>`, `← Needs you`, `← Calendar · <period>`,
  with Esc. On narrow windows it is the sheet's header.

### Changed

- **The sidebar starts with an account header:** initials, name, workspace and role, and a live dot that
  replaces the "As of" line. Its menu holds Account, Theme System/Light/Dark, Keyboard shortcuts, the
  workspace switch and Sign out. The sidebar footer is gone.
- **The Account page is one column:** a profile header, connected apps grouped by app (one Revoke per
  connection), a calendar status line, and the password form behind a button. The calendar link panel moved
  to the Agenda page, below "Actionable since this morning".

## [3.1.0] — 2026-11-15

Server 3.1.0 and plugin 3.1.0. Additive: an item without dates behaves exactly as before. Three migrations:
`ItemDates`, `CalendarFeeds` and `WaitKind`. Recurring dates are not in this release (phase 2).

### Added

- **`due` and `not_before` on any item:** `work_create` and `work_update` take each as a day (`YYYY-MM-DD`,
  that whole day in the workspace's time zone) or an ISO date-time with an offset; `not_before` after `due`
  is refused, and `""` clears a date. Each change is journalled as `dates_changed {field, from, to}`;
  `work_get` prints the dates, the slip count and `late` for an item closed after its due (migration
  `ItemDates`).
- **A workspace time zone:** an IANA name, UTC by default, read at query time;
  `GET|PATCH /api/admin/tenants/{id}/settings` (admin only), and a Time zone field on the workspace page.
- **`work_agenda(until, since?, scope?)`**, every role: OVERDUE, DUE BY `until`, and ACTIONABLE SINCE
  `since` (its `not_before` came or its last blocker closed), for an orchestrator that checks on a schedule.
  `GET /api/v1/agenda` returns the same query as JSON.
- **The `wait` kind** (migration `WaitKind`): something outside the work, such as a client's email, that
  blocks a task, with its `due` as the chase date. It is never on `work_next`, and closes with what arrived
  as its evidence: `work_status(…, "done", reason:)`, or a worker's `work_report(…, status:"done", verify:)`.
- **Dates in the brief and attention:** a DATES block when something is overdue or due within three days;
  attention lines for overdue items and items due soon that are still blocked; an open assumption past its
  `revisit_at` shows as due.
- **Plan audit check `due-after-parent`:** an open child due after its parent is due.
- **Calendar feed:** `GET /api/calendar/{token}.ics`, the due dates of the open items a user can see, as
  all-day or timed events; the user creates, replaces and revokes it under `/api/session/calendar` and on
  the Account page. Only the token's SHA-256 is stored (migration `CalendarFeeds`).
- **Dashboard:** date chips (due, overdue, not before, late, slips) on run rows and the item page, a *Due*
  filter on a run, the **Agenda** page by day (`/agenda`, and *Go to Agenda* in the palette), and an
  overdue kind and filter in Needs you; the inbox gains the `overdue` kind.
- **Plugin skills:** `/workman:plan` sets `due`/`not_before` when the human names a date and models a wait on
  something outside as a `wait` item; `/workman:controller` and `/workman:orchestrate` start a scheduled
  check with `work_agenda`. `docs/concepts.md` has a *Dates* section with recipes.

### Changed

- **`work_next`** leaves out an item whose `not_before` has not started and ranks overdue, then due-today
  items ahead of priority; undated items keep their order among themselves.
- **Run page:** with an item open there is a way back to the run's details: a *Run* link at the end of the
  filter bar, a click on the selected row or phase head, and Esc with the panel docked (also on Needs you).

## [3.0.3] — 2026-11-07

Server 3.0.3 (dashboard only). No migration; the plugin stays 3.0.1.

### Dashboard

- **Needs you has a filter bar** like a run page's: *All*, *Questions*, *Blocked*, each with its count
  (`?kind=`); the filter stays when a row is opened beside the list, and ↓/↑ walk only the rows it shows.

## [3.0.2] — 2026-11-06

Server 3.0.2 (server and dashboard). No migration; the plugin stays 3.0.1.

### Server

- **`POST /api/agent-sessions` takes `takeoverFrom`:** with `replace: true`, a launcher renamed under the same
  user (`foreman/x` → `supraman/x`) takes its own row when `takeoverFrom` equals the row's `launchedBy`; the
  row keeps its id, claims and history, and `session_launcher_taken_over` records `from` and `to`. Every other
  launcher mismatch is still `409`.

### Dashboard

- **Keyboard:** ↓/↑ (and Home/End) walk a run's plan and show each item in the detail panel; the same keys
  walk Needs you, Backlog, a project's runs and Activity. Alt+↓/↑ (⌥ on macOS) open the next/previous run
  in sidebar order. `?` and the palette's *Keyboard shortcuts* list every key (doc 13, Keyboard). Keys never
  act in a text field or while a dialog is open.
- **Sidebar tip:** a run or project shows its whole title and its full ref beside the link on hover or focus.
- **Needs you is a decision list:** each question or blocked item is a row with its title first, the kind
  and ref muted below and the one line of why; it opens beside the list (`/inbox/{item}`), and an item
  answered meanwhile stays struck through until you move on. Housekeeping is one collapsed line per kind
  and run; unread notes are no longer shown. The overview's top five use the same row.

## [3.0.1] — 2026-11-06

Server 3.0.1 and plugin 3.0.1. No migration.

### Server

- **A rotated refresh token still redeems for 10 minutes** (was OpenIddict's 30 seconds), so a client that
  refreshes late or twice no longer has every token of its authorization revoked.
- **A refresh token reused past that window is logged** at Warning under `Workman.Auth.OAuth.RefreshReuse`,
  with the client id and the authorization id, never the token.
- **`GET /api/v1/inbox` rows carry structured fields** beside `what` and `call`: `audience`, `detail`,
  `actor`, `tree`, `target`, `count` and `url` (doc 10); the dashboard's Needs you page reads them.

### Plugin

- **Minted tokens and launch records move to `~/.workman/agents/`** (directory `0700`, files `0600`):
  `mcp-<name>.json` and `<name>.json`. Nothing secret is written into the repo any more, so the
  `.claude/briefs/` gitignore check is gone; `agent_stop` and a failed launch delete the config. The old
  `.claude/briefs/mcp-<name>.json` and `os.tmpdir()`/`CLAUDE_PLUGIN_DATA` locations are not read (no
  migration). A name that is still recorded is refused until `agent_stop`; names may not start with `mcp-`.
- **`agent_launch` refuses a shadowed `repo_root`**: a local-scope (`~/.claude.json`) or project-scope
  (`.mcp.json`) `workman` entry there would replace the worker's minted one. The check is
  `find-shadows.mjs`'s, shared with setup.
- **`server.json` is read as `new URL(url).origin`**: a trailing slash, an upper-case host or a default port
  are accepted; a path, query or credentials, or an `mcpName` other than `workman`, are refused.
- **Never-probe where a stuck agent looks**: the agents server instructions, the `agent_launch` description
  and the server.json, sign-in, mint and launch refusals carry it, each naming its next step
  (`/workman:setup`, `agent_signin`, or the human runs `/mcp` → workman). The worker header says: a failing
  `work_*` call or only authenticate tools also mean `BLOCKED no Workman tools`; never authenticate, never
  `claude mcp`. `workman.role` `"none"` says it runs with your own MCP servers and identity.
- **Auth-cache clear** edits the cache in the `CLAUDE_CONFIG_DIR` the worker is spawned with, and re-reads it
  just before writing.
- **setup.sh**: a kept registration that points elsewhere now writes `server.json` for that registration's
  origin (or says why not), so `server.json` matches the registration in use; `next` says `already registered`
  for a kept one; the shadow check also reads the `.mcp.json` of every project `~/.claude.json` lists.
- **session-header.mjs** kills its lookups' whole process tree on its time budget (`taskkill /T /F` on
  Windows, the process group elsewhere).

## [3.0.0] — 2026-11-06

Server 3.0.0 and plugin 3.0.0. No migration.

### Plugin

- **Setup is OAuth only.** `/workman:setup` registers `workman` with OAuth sign-in and writes
  `~/.workman/server.json` (`{"url", "mcpName"}`), which every plugin tool reads; there is no default server.
  `--auth` and `--role` are gone, and so is `setup.ps1` (`setup.sh` runs under Git Bash on Windows). The
  install's `.env` holds the dashboard and Postgres passwords only. `--dry-run` reads the existing registration
  from Claude Code's config file instead of `claude mcp get/list`.
- **agents server.** `agent_launch` takes the Workman server from `server.json` only: `workman.env_file` and
  `workman.url` are removed, and `agent_signin`/`agent_signout` take no parameters. Before a minted launch it
  deletes the stale `workman` entry from Claude Code's `mcp-needs-auth-cache.json`, and the protocol header
  tells a worker without `work_report` to send `BLOCKED no Workman tools`. The fallback launch scripts
  (`Start-NestedAgent.ps1`, `start-nested-agent.sh` and their `Stop-` twins) are deleted.
- **Never probe.** The agents, controller and setup skills tell agents never to run `claude mcp get`,
  `claude mcp list` or a `claude` process to check Workman: a token-less request leaves a needs-auth entry
  that makes Claude Code skip every server named `workman` for 15 minutes, launched workers included.
- **Skills rewritten** for size: legacy text removed, restatements of the server instructions and of
  `/workman:agents` cut from the other skills.

### Removed

- The static role tokens and the reader token. `Workman:Auth:WorkerToken`, `OrchestratorToken`, `ControllerToken`
  and `ReaderToken` (`WORKMAN_WORKER_TOKEN`, `WORKMAN_ORCHESTRATOR_TOKEN`, `WORKMAN_CONTROLLER_TOKEN`,
  `WORKMAN_READER_TOKEN`) are no longer read, and `Workman:Workspace`, their workspace binding, goes with them.
  People sign in with OAuth; agents use the per-session `wss_` tokens a signed-in session mints; the dashboard
  keeps its cookie. A former static token is answered 401. The bearer scheme is now `WorkmanSessionToken`.
- A worker or orchestrator session named by `X-Workman-Agent` or `X-Workman-Client`: only an OAuth caller names
  its session by header (or `work_session`) now; a minted token's session is its credential's.

### Changed

- Every request that ends 401 logs one Information line (`Workman.Auth.Challenge`): method, path,
  `X-Workman-Client`, `X-Workman-Agent`, `User-Agent`, whether an `Authorization` header was present, and why
  each bearer scheme refused it. Never the `Authorization` header's value.
- The server instructions tell agents never to run `claude mcp get/list` or start a claude process to check
  Workman.

## [2.4.2] — 2026-11-06

Server 2.4.2. The plugin stays at 2.3.3. No migration.

### Added

- The dashboard's Brief tab shows the rules the brief clipped. Its `+n more — read work://workspace/conventions`
  line is a link that opens every rule active in the item's scope below the brief, from the new
  `GET /api/v1/items/{id}/conventions` (doc 10), the same text the MCP resource returns for that item.

## [2.4.1] — 2026-11-05

Server 2.4.1. The plugin stays at 2.3.3. One migration, `ClaimWorkspacePolicy`; back up before upgrading.

### Changed

- `claim`'s row-level policy compares the claim's own `key_workspace_id` with the tenant instead of reading its
  item. The column is backfilled from the item and made `NOT NULL`; a write must still name an item of the
  tenant. The project-access check the item lookup carried is now claim's own `project_access` policy, the one
  `verification` has. The expired-claims attention read no longer builds a hashed subplan over every item of
  the workspace: 2.71 → 0.66 ms per run and 2.76 → 1.24 ms per project on the 5k seed (doc 15 §7.2).
- `work_constrain` explains what a rule without `scope` does: it binds every project in the workspace, and the
  other projects read it as their own. The `scope` parameter keeps an unscoped rule to one that holds in any
  repo or language, and a rule recorded without a scope says so in its result: if it names a repo, a language,
  a stack or a host, retire it and record it again with the project as its scope.


## [2.4.0] — 2026-11-04

Server 2.4.0. The plugin stays at 2.3.3. No migration.

### Added

- `work_update` moves a repo between projects or removes it from one, with no database edit.
  `work_update(ref:"<project>", repo:{remote, root}, take:true)` moves those keys from the project that holds
  them, in one transaction and for every user: each user's root keeps its user, so their `work_brief(repo:…)`
  opens the new project too. `work_update(ref:"<project>", unbind:{remote, root})` removes the remote and the
  root for every user it is bound for in that project; a project left with no key stays a valid, unbound
  project. Both need an orchestrator and membership of every project involved: rows of a project the caller is
  not a member of stay where they are, and the bind is refused as before. Each move or unbind journals a `repo`
  event on every project it touches. The "already bound to project X" refusal now names the `take:true` call.

### Fixed

- `work_get(include:"deps")` link lines print the other end of a link as a ref that resolves to it alone, as
  the `←` flag on the same item does. A link survives `work_move`, and an item moved to another project printed
  by its bare ref, which read as an item of the current run.

## [Plugin 2.3.3] — 2026-11-04

- Changed: `/workman:import` writes self-contained records. A record's title, intent, criteria and body
  inline everything it needs, and `source` is provenance only, so the planning files may be deleted after
  the import (by the human, never by the import) without losing anything. References are kept only to
  living contracts (`CLAUDE.md`, `AGENTS.md`, rule files, kept specs and ADRs) and to code. A re-import
  rewrites records that still point into a planning file, and the final check asks of every record
  whether it would survive its source file being deleted.

## [Plugin 2.3.2] — 2026-11-04

- Changed: `/workman:import` in a session without the import grant no longer stops with a one-line
  refusal. It says in plain words why that session cannot write an import, and offers to start one that
  can (`agent_launch` as orchestrator with `grants: ["import"]`, the repo as cwd, the human's arguments
  as its prompt), running `agent_signin` first when it is not signed in.

## [2.3.2] — 2026-11-04

Server 2.3.2. The plugin stays at 2.3.1. No migration.

### Changed

- The dashboard reads the run boards in one `GET /api/v1/boards` call instead of one `/api/v1/runs/{id}/board`
  per run, so a page opens without waiting on a board per run and the sidebar bars arrive together. The new
  endpoint returns every unarchived run's board the caller can see, in the overview's order, or with
  `runs=<id>,<id>,…` (at most 200) just those; each board is the one `/runs/{id}/board` returns, read from one
  snapshot. A live frame re-reads the boards of the runs it names in the same single call.

## [2.3.1] — 2026-11-03

Server 2.3.1 and plugin 2.3.1. No migration.

### Fixed

- A blocker in another run or project prints as a ref that resolves to it alone. Links are workspace-wide, but
  the `work_get` and `work_tree` blocked-by flag (`← 3`), the `work_threads(include:"deps")` lines and the
  `work_audit` dep rows printed the blocker by its bare ref, which could name a different item or several. A
  blocker in the waiting item's run still prints bare; one anywhere else prints the shortest ref that resolves
  to it alone, such as `other-project/r1/3`, and the call hints on those lines use the same string.

## [Plugin 2.3.1] — 2026-11-03

- Changed: the agents skill names `agent_launch` without the `mcp__plugin_workman_agents__` prefix. A session
  that adds the plugin's `agents` server to its own MCP config (as `--strict-mcp-config` sessions must) lists
  it under another prefix, such as `mcp__agents__agent_launch`.

## [2.3.0] — 2026-11-03

Server 2.3.0 and plugin 2.3.0. No migration.

### Added

- A task close names the findings it leaves open. When `work_status(ref, "done")` succeeds on an item with
  open non-blocker findings directly under it, the result lists up to three as `ref  title`, counts the rest,
  and gives the two calls that resolve them (`to:"done", commit:…` and `to:"deferred", target:"backlog"`).
  The close still goes through. No migration.

- Open findings are shown as what they are. Findings are still never part of an "X of Y", but a run page could
  read "8 of 10 done" over dozens of open findings listed flat among its tasks. The run page now lists the
  findings filed directly on the run in their own "Findings" group after the tasks and phases (a task's or
  phase's own findings stay under their owner), and its header says "N findings open" beside "X of Y done".
  `work_tree` prints the same count after a container's rollup (`8/11 done · 3 findings open`), and the
  `/api/v1` rollup carries `findingsOpen`: the unclosed findings anywhere below the item. The header reads that
  field. No migration.

### Changed

- A run or phase no longer closes over open findings. Every open finding anywhere in its subtree, at any
  severity and depth, is now an unmet condition of `work_status(run|phase, "done")`, listed up to three with a
  count of the rest, each with its resolving calls (done with a commit, cancelled with a reason, or deferred
  with a target, which moves it out of the run). Tasks and sub-tasks are unchanged: a minor finding still does
  not hold a task close. No migration.

- The dashboard's prompts say who owns a finding. `finalize-run` resolves or moves every open finding in the run
  (done with the commit that fixed it, deferred with a target and the reason, or moved under the unit that will
  fix it); `audit` ("Did we cheat?") looks for a finding still open under an item marked done; `finalize` and
  `cleanup` give every finding left open an owner. A run does not close while a finding under it is open.

### Plugin 2.3.0

- Changed: the controller, plan and orchestrate skills and `docs/language.md` teach the same practice. A finding
  belongs to the item it sits under: when an audit or a review becomes units, each finding moves under the unit
  that will fix it (`work_move`), and when that unit closes it resolves each finding under it - done with the
  unit's commit, or deferred with a target and the reason.

## [2.2.0] — 2026-11-03

Server 2.2.0 and plugin 2.2.0. No migration.

### Fixed

- One run, one "X of Y". `work_tree` counted every descendant (phases with children included) and `work_brief`
  counted tasks and sub-tasks only, while the dashboard and `/api/v1` count leaves plus childless phases and
  features. All of them now use that one definition (`WorkmanQueries.Counted`), so the same run, phase or
  project shows the same done/total everywhere. The run, gate and project briefs say "N of M done" instead of
  "N of M tasks done", since the count is no longer only tasks. No migration.

### Plugin 2.2.0

- Added: `/workman:setup --url <origin>` (`setup.ps1 -Url`) registers a **remote** Workman server, such as the
  hosted `https://work.supraman.ai`, as well as the local Docker one. It touches no Docker and writes no `.env`;
  it copies the session helper to `~/.workman/`, proves the server asks for sign-in (`POST /mcp` without a token
  answers `401` with a `resource_metadata=` link that answers `200`) before it registers anything, then registers
  `<origin>/mcp` with OAuth and the helper and runs the shadow check. An existing registration that points
  elsewhere is kept unless `--force`, which re-points it. `--url` refuses the local-install flags and tokens
  (`--clone`, `--port`, `--project`, `--image-version`, `--update`, `--backup`, `--restore`, `--auth token`,
  `--role`). The README and [docs/install.md](docs/install.md) now connect the hosted server this way.
- Fixed: `setup.ps1` wrote the session helper's `headersHelper` with a trailing backslash.


## [2.1.0] — 2026-11-03

Server 2.1.0 and plugin 2.1.1: the 1.x rename workarounds go, and rules number correctly again. One additive migration (`ConstraintRefAllocator`).

### Changed — the dashboard's prompts state the goal

- The copy-paste prompts (`PromptCatalogue`, doc 13) no longer spell out `work_*` calls. Each states its goal
  in the words of the new [docs/language.md](docs/language.md), starts from the brief of the scope it was
  copied from, and still proposes first and waits for a yes before it closes, cancels, defers, merges, moves
  or archives.
- New prompts: *Plan a feature*, *Clean up* (replaces *Housekeeping*; its count is the project's open items),
  and *Step back* on a project; *Finalize run*, *Step back* and *What's blocking* on a run; *Still needed?* on
  an item. *Status report* reads *Where are we*, and the run's *Audit* reads *Did we cheat?*.
- *Review rules* on a project and a run, shown while a binding rule is active in scope: realign the rules with
  the current code and the human's later decisions, propose keep, reword, retire or rescope and the missing
  rules, and never retire a red line without an explicit yes for it.
- `docs/language.md`: the vocabulary for talking to an AI that uses Workman, with example conversations.

### Fixed

- `work_constrain` numbers a new rule past the rules of projects the caller is not a member of. Its probe read
  `constraint_rule` under project access, so it offered a `C…` a hidden rule held and every new rule was refused by
  `constraint_ref_unique`. The number now comes from `workman_free_constraint_ref` (migration
  `ConstraintRefAllocator`), which counts every rule of the workspace and returns only the number.

### Removed

- Server: the OAuth scope aliases `workstate.read` and `workstate.sessions`. An authorize, token or refresh
  request naming one is refused with `invalid_scope`; a token granted under one before the upgrade no longer
  reaches `/api` (`403`), so its client signs in again for `workman.read` / `workman.sessions`. A client row
  registered under 1.x keeps its inert `scp:workstate.*` permissions beside the 2.0 ones.
- Dashboard: the one-time move of a remembered choice from its `workstate.*` localStorage key to `workman.*`.
  A choice still stored under the old key is forgotten once: the default applies.
- Plugin (`/workman:setup`): the move of a 1.x `workstate` registration to `workman` (`move-registration.mjs`).
  Setup now registers `workman` beside it; remove the old one with `claude mcp remove workstate -s <scope>`.

### Plugin 2.1.1

- Removed: `agent_launch` no longer accepts `workstate: {…}`, the 1.x name of `workman: {…}`; it is refused as an
  unknown parameter.

## [Plugin 2.0.1] — 2026-11-02

- `agent_launch` accepts `workstate: {…}` as the 1.x name of `workman: {…}` (one or the other, not both), so a
  Supraman 0.1.2 repo-controller can still launch units. It goes when Supraman has switched.

## [2.0.0] — 2026-11-02

Server 2.0.0 and plugin 2.0.0 ship together: the rename to Workman is complete. Also in this release:

- The .NET projects, namespaces and types are `Workman.*` (`server/Workman.slnx`; the image runs `Workman.Api.dll`).
- The skills, the agents MCP, the setup scripts and the docs say Workman in their prose and messages.

### Server 2.0.0 — every machine-facing and stored name says workman

The compatibility window 1.2.0 opened closes here: the old names below are **no longer read**, except the
two OAuth scopes.

| What | 1.x | 2.0 |
|---|---|---|
| settings section | `WorkState:*` (`WorkState__*`) | `Workman:*` (`Workman__*`) |
| connection string | `ConnectionStrings:WorkState` | `ConnectionStrings:Workman` |
| environment | `WORKSTATE_<X>` (`_PUBLIC_URL`, `_TRUSTED_PROXIES`, `_HEALTHCHECK_URL`, the compose ones…) | `WORKMAN_<X>`, same suffix; `WORKMAN_PUBLIC_URLS` unchanged |
| compose defaults (`server/compose.yml`, `compose.dev.yml`) | project `workstate`, volume `workstate-db-data`, `POSTGRES_DB`/`POSTGRES_USER` `workstate` | `workman`, `workman-db-data`, `workman` (dev: `workman-dev`, `workman-dev-db-data`) |
| request headers | `X-WorkState-*` read beside `X-Workman-*` | `X-Workman-*` only |
| response header on `/api/v1/*`, `/api/stream` | `X-WorkState-Api` and `X-Workman-Api` | `X-Workman-Api` only |
| dashboard cookie | `workstate.dashboard` | `workman.dashboard` |
| auth schemes, claim types | `WorkState*`, `workstate:*`, `workstate_*` | `Workman*`, `workman:*`, `workman_*` |
| data protection | application `workstate`, key-ring purpose `WorkState.OAuth.Keys` | `workman`, `Workman.OAuth.Keys` |
| OAuth scopes for `/api` | `workstate.read`, `workstate.sessions` | `workman.read`, `workman.sessions` advertised; **the old two stay accepted** in authorize, token and refresh requests, granting the same access, until Supraman has switched |
| consent form field | `workstate_tenant` | `workman_tenant` |
| MCP resources | `workstate_*`, titled "WorkState: …" | `workman_*`, titled "Workman: …" (`work://` URIs unchanged) |
| server instructions, prompts | "WorkState is the work tracker…", "WorkState project …" | "Workman …" |
| dashboard storage | `workstate.*` | `workman.*`; a 1.x value is moved once on first read |
| `server/plugin.mcp.json` | server `workstate`, `WORKSTATE_TOKEN` | `workman`, `WORKMAN_TOKEN` |

**Database migration `WorkmanNames`.** The request path's role `workstate_app` is replaced by `workman_app`:
created if missing, given this database's grants and default privileges as TenantRls gave them, and the old
role loses them here and is dropped once no database of the cluster grants it anything (a role is the
cluster's, so it is not renamed under another 1.x database). The functions `workstate_hidden_projects`,
`workstate_project_access` and `workstate_bump_access_seq` become `workman_*` (the policies and triggers hold
them by oid and are unchanged); `doc_block_revise` reads `workman.actor`; the journal notifies on channel
`workman`. A client registered under 1.x gains the `workman.*` scope permissions beside its old ones. Earlier
migrations are unchanged and still create the 1.x names, so a fresh database and a 1.2.0 one take the same
path. Down restores the 1.x names.

**What you do.** Rename every `WORKSTATE_*` variable in your `.env` to `WORKMAN_*` and every `WorkState__*`
override to `Workman__*`. The data-protection keys change purpose, so every OAuth client and dashboard
session **signs in again**; that is expected. The OAuth signing and encryption keys a 1.x server stored can no longer be
unprotected, so the server replaces them on its first start instead of failing every request. Clients that still send `X-WorkState-*` headers must send
`X-Workman-*`. The image `ghcr.io/getsupraman/workman`, the `work_*` tools, `work://` URIs, `/api/v1/*`,
`/api/stream`, `/mcp`, the well-known paths and the agent-session mint and its body are unchanged.

### Plugin 2.0.0 — every machine-facing name is `workman`

Plugin 2.0.0 goes with server 2.0.0 and needs it: it sends only the 2.0 names. The 1.x `workstate` names
that 1.2.0 still accepted are gone, with one exception, the OAuth scope aliases (below).

- **`/workman:setup`** (`setup.sh` / `setup.ps1`): the home is `~/.workman` (`%USERPROFILE%\.workman`),
  the compose project and volume are `workman` / `workman-db-data`, the `.env` it writes has `WORKMAN_*`
  keys and `POSTGRES_DB` / `POSTGRES_USER` `workman`, and the registration is `workman`. A `workstate`
  registration is still moved to `workman`, now with its `X-WorkState-*` headers renamed `X-Workman-*`
  and its `headersHelper` pointed at the new home.
- **The pull-only `compose.yml`**: project `workman`, `Workman__*` settings, `ConnectionStrings__Workman`,
  `WORKMAN_*` variables, database and user `workman` by default.
- **`session-header.mjs`** sends `X-Workman-*` only; **`find-shadows.mjs`** checks `workman` only.
- **The agents MCP**: `agent_launch`'s parameter is `workman: {role, env_file, url, ttl_hours, grants}`
  (was `workstate`); an `env_file` is read for `WORKMAN_CONTROLLER_TOKEN` / `WORKMAN_ORCHESTRATOR_TOKEN`;
  the structured results carry `workman` instead of `workstate`; the OAuth sign-in asks for
  `workman.sessions offline_access`; the grant store is `~/.workman/grants.json` (`WORKMAN_GRANTS_FILE`);
  the state directory is `workman-agents` only (an old `rlarch-agents` is no longer read); a launched
  agent gets `mcp__workman` and no special handling of `mcp__workstate`.
- **`server/deploy/multi-deploy`**: project, volume and Traefik router/service/middleware names
  `workman`; `WORKMAN_*` keys in `compose.yml` and `gen-env.sh` (default version 2.0.0); `backup.sh`
  dumps with the container's own `POSTGRES_USER` / `POSTGRES_DB`; the systemd units are
  `workman-backup.service` / `.timer`.
- Skills and docs use the 2.0 names in every instruction and example.

### Upgrading from 1.x to 2.0

Server 2.0 reads none of the 1.x `workstate` names. For clients, scripts and deployments:

- Environment: every `WORKSTATE_<X>` is `WORKMAN_<X>` (`WORKMAN_PUBLIC_URLS`, `WORKMAN_HOSTS` unchanged);
  settings `WorkState:*` / `WorkState__*` are `Workman:*` / `Workman__*`, and `ConnectionStrings:WorkState`
  is `ConnectionStrings:Workman`.
- The home is `~/.workman`, the compose project and volume `workman`, the registration `workman`.
- Headers: send `X-Workman-*`; `X-WorkState-*` is ignored, and `X-WorkState-Api` is no longer sent.
- OAuth scopes are `workman.read` and `workman.sessions`; **`workstate.read` and `workstate.sessions`
  stay accepted as aliases** until Supraman has switched.
- **Everyone signs in again**: the key ring is new, so 1.x cookies, OAuth grants and refresh tokens no
  longer open the server (`/mcp` → Authenticate; `agent_signin` again for the agents MCP).

## [1.2.0] — 2026-11-02

Server 1.2.0, plugin 1.1.0. No database migration since 1.1.4.

### Changed — the machine-facing names are now `workman`

The product has been Workman for a while; the names machines use said `workstate`. They now say
`workman`, and **the old names keep working until server 2.0 and plugin 2.0** — no earlier release
removes them.

| What | Was | Is | Old name until 2.0 |
|---|---|---|---|
| MCP `serverInfo.name` | `workstate` | `workman` | the name is the server's own; a client may still register it under any name, `workstate` included |
| registration `/workman:setup` writes | `workstate` | `workman` | an existing `workstate` registration keeps working, and setup moves it |
| tools as a session sees them | `mcp__workstate__work_*` | `mcp__workman__work_*` | follows the registration's name |
| request headers: `Agent`, `Session`, `Launched-By`, `Origin`, `Cwd`, `Foreman-Role`, `Client`, `Write` | `X-WorkState-*` | `X-Workman-*` | read under both names; when both arrive, `X-Workman-*` wins |
| response header on `/api/v1/*` and `/api/stream` | `X-WorkState-Api: 1` | `X-Workman-Api: 1` | sent under both names |
| the agents MCP's `--mcp-config` for a launched agent | server `workstate` | server `workman` | a launched agent with a minted token is denied `mcp__workstate` |

Not renamed: the `work_*` tools, `work://` URIs, the `WorkState.*` projects, the `WorkState__*` settings
and `WORKSTATE_*` variables, the database and its user, the compose project, cookies, the OAuth scopes,
`~/.workstate`, and `agent_launch`'s `workstate` parameter. The JSON body of `POST /api/agent-sessions`
is unchanged.

**What you do:** re-run `/workman:setup`. Without `--name` it finds the `workstate` registration in the
same scope and moves it to `workman` — same url, headers and `headersHelper`, by `claude mcp add-json`
then `claude mcp remove`, without printing its token — and installs the session helper that sends both
header families. Then, in each open Claude Code session, `/mcp` → **Reconnect**. A registration that
signs in with OAuth asks for a **new sign-in** under its new name: `/mcp`, pick `workman`,
**Authenticate**. That is expected; the old grant stays valid until it is revoked or expires.

Scripts and other clients that send `X-WorkState-*` headers, read `X-WorkState-Api`, or name the server
`workstate` in their own `--mcp-config` need no change before 2.0.

### Added — one server, several public URLs

- `WorkState:PublicUrls` (environment `WorkState__PublicUrls`, or `WORKMAN_PUBLIC_URLS`): further origins
  the server is reached on, comma-separated, after `WorkState:PublicUrl`. Each origin is its own OAuth
  issuer and resource; a request is answered as the origin its `Host` names, and a host that names none
  as the first. A token signed in at one origin keeps working there when another origin is added, and
  is refused at the other (its audience is per origin). An entry that is not an absolute http(s) URL
  stops the host from starting.
- `server/deploy/multi-deploy/compose.yml`: `WORKMAN_PUBLIC_URLS`, and `WORKMAN_HOSTS`, the Traefik rule
  for both routers (unset, `Host(WORKSTATE_HOST)` as before).

### Fixed

- The dashboard lists an open phase or feature with no children under **Open**, and the progress
  rollups (dashboard and `/api/v1`) count it as one item instead of none.

### Plugin 1.1.0

- `/workman:setup` registers `workman` and moves a `workstate` registration (above); `-Agent`/`--agent`
  registrations send `X-Workman-Agent` and `X-WorkState-Agent`.
- `find-shadows.mjs` checks both names; `--name` may be repeated.
- `session-header.mjs` sends `X-Workman-Client` / `X-Workman-Agent` and their `X-WorkState-*` twins.
- `agent_launch` writes a `workman` server into the agent's `--mcp-config` and allows `mcp__workman`.
