# 07 — The guards: transitions, claims, and forced closure

> The product's whole claim is that **state which is the primary write gets maintained, and state
> which is narrated does not**. These guards are what make the write primary. Everything else is
> plumbing.
>
> Measured context: across 181 real files, **424 of 502 checkboxes are still open** — 84.5% — in runs
> whose ledgers declare them finished. Nothing refused those closures, so nothing happened.

---

## 1. Where a rule lives

U1 put most of the schema's rules **in Postgres**, with errors that name the fix. That is the right
default and U4 must not re-implement them in C#.

| Rule | Lives in | Why there |
|---|---|---|
| duplicate `ref` in a run · `blocks` cycle · resolution without `done` · `closed_at` consistency · two live write-claims on one tree · an edited `event` | **Postgres** (U1) | Cannot be bypassed, not even by a bug in the tool layer. Catch `PostgresException`, surface its message. |
| the `done` **pre-conditions** (criteria, verification, children, findings, commit) | **the tool layer** (U4) | They are a *policy* with an override, and they need to produce a multi-line remedial message. A constraint can only say no. |
| an item's parent is a kind its `item_kind.allowed_parent_kinds` names, and an empty list — only `project`'s — is a root (`work_create`, `work_move` m62, `work_import`; one shared check since m63) | **the tool layer** | The refusal names the calling tool, the kinds the item may sit under and the call that works: a parentless non-project gets `parent:"<a … ref>"`, a project with a parent "a project is a root; omit parent". A root is where project access keys: a project moved under another project's run would take that project's membership, and a non-project root would sit outside every project with no members. |
| an item created under a **project or its backlog run** names its `ref` (`work_create`, m66). Inside any other run the server still numbers it | **the tool layer** | There a human picks work by name, and `1`, `2` say nothing. Every unnamed item of the batch is listed in **one** refusal, nothing is written, and each names a `ref:` that is free in its scope: the title as a lowercase ASCII kebab slug, at most 4 words and 32 chars, stop-words dropped, `-2`, `-3` when taken. Which run is the backlog is the resolution `target:"backlog"` uses (§4). |
| claim **expiry** | **both** — the unique index in Postgres, the TTL sweep in the tool layer | The index makes overlap impossible; the sweep makes expiry *visible*. |

**The test of where a rule belongs:** if violating it should be impossible, it is a constraint. If
violating it should be possible but recorded, it is a guard.

**A constraint firing is a refusal, never an exception** (doc 04 §3). Every write path that can reach
one catches the `PostgresException` and answers `REFUSED` with a callable route. Where the tool layer
can name more than the schema message — a claim index firing names the item holding the claim, its
agent and when its lease lapses — it re-reads and says so. And because a concurrent writer can take a
ref, seq or claim between any check and its insert, the MCP write tools carry a last net: an uncaught
`PostgresException` comes back as `REFUSED … — the schema refused it.` with *retry the call* as its
first route, not as *"An error occurred invoking …"*.

---

## 2. The transition table

```
        ┌──────────────────────────── work_status(to:) ────────────────────────────┐
open ──▶ ready ──▶ in_progress ──▶ review ──▶ done
  │        ▲            │             │
  │        └────────────┴─────────────┘   (rework: review/in_progress ──▶ in_progress)
  │                     │
  ├──▶ blocked ─────────┘
  │
  ├──▶ cancelled          (terminal, requires reason)
  ├──▶ superseded         (terminal, ONLY via a `supersedes` link — never set directly)
  └──▶ deferred           NOT A STATUS. A move. See §4.
```

| From | To | Guard |
|---|---|---|
| `open` | `ready` | every `blocks` predecessor is `done`/`cancelled`/`superseded`. Otherwise refused, naming them. |
| `ready`/`open` | `in_progress` | **acquires a claim** (§5) on the working tree: `tree:` if given (a worktree path or branch, normalised — doc 02 §10), else the run's key. Refused if another live claim holds this item, or a write-claim holds this tree — **including one the same agent holds on another item**. Every key locks within its workspace, a path as much as a name: another tenant's claim on the same tree never holds it. The refusal names the holding item (qualified ref), its agent and when its lease lapses, and the moves: release it (`work_status(holder, review)`), retake once the lease lapses (with the same `tree:`), claim your own worktree with `tree:` if none was given, or work another tree. Only the holder re-taking its own item passes: that extends the lease. A claim taken *for* a session (`for_session`, doc 11) is also re-taken by the session that claimed it, which makes it the holder again. The holder is the same session; a claim with no session is the caller's only for the same agent name **and** the same user (`holder_user_id IS NOT DISTINCT FROM` the caller's), so another user's `controller` is refused and never told the claim is theirs. |
| `in_progress` | `blocked` | requires `reason`. Records a `blocked` event. |
| `in_progress` | `review` | free. |
| `review`/`in_progress` | `done` | **the five conditions, §3.** |
| `ready`, once started | `done` | **the five conditions, §3**, unchanged. Only for an item with `started_at` set — one the sweep returned to `ready` before leases stopped moving status (doc 16 §2); a lapse now leaves the item `in_progress`, and it closes from there. A never-started `ready` item is still refused: `done is not reachable from ready`. |
| `open`/`ready`, with the bundle | `done` | **the five conditions, §3**, unchanged, checked after the call's own `verify` and `criteria` are written in the same transaction (the one-call close, below). Without `verify` or `criteria` a never-started item is refused as above. |
| `review`/`in_progress` | `in_progress` | rework. Records the attempt count; **a fresh worker, not the old one** — that is orchestration doctrine, not a schema rule. |
| any non-terminal | `cancelled` | requires `reason`. `destructiveHint: true`. |
| any | `superseded` | **not directly.** `work_link(supersedes)` sets it in the same transaction (U1 trigger), and the same transaction moves the target's unconsumed notes to the replacing item (F-08). |
| any non-terminal | `deferred` | **a move, §4.** |

**Releasing the claim** happens automatically on leaving `in_progress` by any route.

> **Changed 2026-10-26 (lease-ready).** An unnamed controller's 30-minute lease lapsed while a nested
> agent worked for hours; the sweep moved the item to `ready`, and `done` was then refused *"not
> reachable from ready"* until a ceremonial `work_status(in_progress)`. A lapsed lease is a timer, not
> a return to the queue, so a started item now closes from `ready` — every §3 condition still applies,
> and the evidence it reads is all of the item's verifications, not those of the current claim.

> **Changed 2026-12-04 (ops-feedback/2, doc 16 §2).** A lapsed lease no longer moves the status at all:
> the item stays `in_progress`, unattended, and closes from there. The `ready` row above remains for items
> the sweep returned to `ready` before this change.

> **Changed 2026-10-22 (ws/8).** The `in_progress` row locked the run: every unit fell back to the
> run's key, so two units of one run in separate git worktrees could not both be in progress — the
> shape `/workman:controller` runs. `work_status` now takes `tree:`; one writer per worktree, many per
> run. Without it the behaviour is unchanged, except that a ref-scope fallback key no longer collides
> with a same-named run in another workspace. An expired claim's attention line names its tree and
> retakes with it.

> **Changed 2026-10-29 (m62 claim-holder-user).** A claim with no session was the caller's own whenever
> the agent name matched, and every OAuth controller is named `controller`: user B could retake user A's
> `in_progress` item and was told A's claim was theirs. A claim now records `holder_user_id`, and a retake,
> the *"that is you"* line, the lease extension and the heartbeat all require the same user. Migration
> `ClaimHolderUser` gave a live claim taken by a session that session's user; the rest keep NULL.

> **Changed 2026-10-28 (m50 tenant-per-request).** A path — a `tree:` path, a run's key, a project's
> repo root — locked server-wide, so a lapsed claim another workspace had not swept refused the same
> tree here. A path is a place on one tenant's disk: every key is now keyed by workspace, and migration
> `ClaimKeyWorkspace` gave the live claims taken before it their item's workspace.

---

## 3. The five conditions for `done`

Refused unless **all** hold. Each maps to a rule the corpus shows being broken:

| # | Condition | The corpus failure it prevents |
|---|---|---|
| 1 | every `item_criterion` is `checked` | 424 unchecked boxes in "finished" runs |
| 2 | ≥1 passed `verification` whose **basis** is allowed for this item (below, "Typed evidence"): **`planned`** with **`run_by = 'orchestrator'`** — if **both** the item's `verify_cmd` and the verification's `command` are present they must match; a null `command` does **not** fail the guard; **`substitute`** with `run_by = 'orchestrator'` and a reason; **`confirmed`**, a person's confirmation (below) — but **only** when the item's `verify_cmd` is empty or explicitly marked `verify_manual`; **`inherited`** with `run_by = 'orchestrator'`, a reason, and a source that still holds | *"worker self-reports of 'tests pass' are the claim you would most regret trusting"* |
| 3 | no child item is open — except a run's own `backlog` phase, which the close carries out (§4) | a phase closed over unfinished tasks |
| 4 | no open `finding` with `severity = 'blocker'` targets it | gate blockers dissolved into prose |
| 5 | for kinds with `requires_commit` **set**: ≥1 `artifact` of kind `commit`. **No seeded kind sets it, `task` included** — see below | *"every accepted task ends in a commit"* — a rule the corpus itself does not keep |

> **Why condition 2 loosened, 2026-09-20.** `verification.command` became nullable (doc 02, import
> finding #1): the corpus records the *result* far more often than the command. The essential
> protection is **`run_by = 'orchestrator'`** — that a human-directed agent ran it, not the worker
> who wrote the code. Command-matching was belt-and-braces, and keeping it mandatory would have
> made the guard unsatisfiable for most real evidence, which teaches agents to reach for `force`.
> A guard that cannot be satisfied honestly is worse than a weaker one.

Conditions 1–5 are checked **together**, and the refusal lists **all** failures at once — doc 06 §6.
Three round-trips to discover three problems reads as an adversarial system and trains an agent to
reach for `force`.

### ⚠ Condition 5 is deliberately dormant, and it should stay that way

U4 flagged that **no seeded kind sets `requires_commit`, `task` included** — so condition 5 is
correct, unit-tested, and can never fire. The obvious fix is a one-row migration setting it true
for `task`, because `orchestrate` says *"every accepted task ends in a commit."*

**Do not.** The corpus does not keep that rule, and it is right not to:

```
3.4  Two-pass resort join + keep the `rid=0` placeholder — ACCEPTED (no commit: zero repo files)
3.R3 Re-ingest + measurement — ACCEPTED (commit pending; the task touched no repo file)
```

Recon, measurement, re-ingest and seeding tasks legitimately touch **nothing in the repo**.
Requiring a commit would make them unclosable, and an agent facing an unclosable task reaches for
`force` — which converts a guard into a formality and trains the habit that defeats every other
guard.

**So `requires_commit` stays per-kind configuration, off by default.** Turn it on for a kind whose
work is *always* a code change, if such a kind is ever defined. The guard exists and is tested; it
is simply not armed for `task`, on purpose.

**This is the third time real data has overruled a rule that sounded like discipline:**

| Rule | Why it could not be satisfied honestly |
|---|---|
| `verification.command` NOT NULL | the corpus records the *result* far more often than the command |
| "a phase is done when its children are" | erases the gate — a finished phase is *ready to gate* |
| "every accepted task ends in a commit" | recon and measurement tasks touch no repo file |

The shared lesson, and it is the most important one in this document: **a guard that cannot be
satisfied honestly is worse than no guard**, because it does not stop the dishonest close — it
teaches every agent the override, and the override then passes through the guards that mattered.

### `force: true`

Allowed on every condition, and **never hidden** — the refusal names it (doc 06 §6). It requires
`reason`, writes a `forced_transition` event, and `work_audit` lists that event
**permanently** (its `forced-closure` check). `work_brief` does not show it.

This is deliberate. An escape hatch that is hidden gets worked around; one that leaves a mark gets
used honestly. `controller` §8's *"do not answer it on their behalf"* has a counterpart here: an agent
genuinely blocked at 3am should be able to proceed **and leave evidence that it did**.

### The one-call close

```
work_status(ref, to:"done", verify:{command, result_line, passed, red_check?},
            criteria:[{id, checked, evidence?}], commit?)
```

An honest close used to cost four calls (claim, `work_verify`, `work_update`, `done`), and under
load agents reached for `force` instead. `verify` and `criteria` bundle those writes into the move:

- **Only with `to:"done"`.** With any other move the call is refused and writes nothing.
- **One transaction, guard last.** The ticks go through `work_update`'s criterion code (an unknown id
  refuses the call), the verification through `work_verify`'s insert with `run_by` from the token
  (`Actor.RunnerFor`), and only then does §3 run, on the result. Without the bundle nothing changes.
- **A refusal writes nothing of the change**: no verification, no tick, no status, no other event. It lists
  every unmet condition at once, as above. What *is* written, after the refused transaction has rolled back and
  in a transaction of its own, is one minimal `refused` event: the tool, the item, the actor, role and session,
  and the reason codes (one per unmet condition, e.g. `criteria_unchecked`, `verification_missing`) — never a
  copy of the arguments. An identical refusal (same actor, item, tool and codes) within 10 minutes of the first
  counts on that event's `refusal_tally` instead of adding one; the journal stays append-only. Journalling never
  changes the refusal the caller gets, and a failure to journal is logged, not retried
  ([16-observations.md](16-observations.md) §4). The same holds for `work_verify` and `work_update` refusals
  that reached an item; one whose ref or move never bound is not journalled.
- **Two more conditions, for the bundle's own run.** `verify.passed:false`, or a `verify.command` other
  than the item's `verify_cmd`, refuses the close even when an older green orchestrator run exists:
  the run in this call is the evidence of this close. `command`, `result_line` and `passed` are
  required. The command rule is the planned basis's: a `verify:{basis:"substitute", …}` says explicitly
  that it ran something else, and why (below).
- **Reachable from `open` and `ready`**, never-started, only with the bundle (§2).
- **A worker cannot close.** `work_status` needs the orchestrator policy, and the writer refuses a
  worker-role caller that supplies the bundle anyway (C344).
- **`force`** still works: the bundle is written, then the force path runs, and the bundle's unmet
  conditions are listed in the `forced_transition`.

The refusals that route to `work_verify` or `work_update` name this form beside them.

`verify` also takes the confirmation form, `{confirmed_by, quote}`, instead of `{command, result_line, passed}`,
under the same rules as `work_verify`'s (below): both fields, none of the run's, never from a worker, and refused
with nothing written on an item whose `verify_cmd` is a real command.

### Confirmation by a person

Many items are not code: a call, a purchase, an approval. Their only honest evidence is a person's word, and
before mcp-fit/4 the only way to close on it was `force`, which the audit lists as forced. A confirmation is that
word, recorded as its own kind of evidence:

```
work_verify(ref, confirmed_by:"Dana", quote:"The supplier called back: the order is placed.")
work_status(ref, to:"done", verify:{confirmed_by:"Dana", quote:"…"}, criteria:[…], commit?)
```

- **A row of its own kind.** A `verification` with `run_by = human`, `passed`, no `command`, and the person in
  `confirmed_by`, their words in `quote` (and in `result_line`, so a reader that knows nothing of confirmations
  still prints their words). Check constraints make a half-written one, or one with a command, unwritable. A
  question's answer stays what it was: a human verification with no person.
- **Both fields, nothing else.** `confirmed_by` and `quote` are required together; a confirmation that also
  carries `command`, `result_line` or `passed` is refused.
- **Never a worker** (C344). An orchestrator, a controller or a human records one; a worker is refused and hands
  back what it heard in `work_report`.
- **Only where the check is a person's** (C343). On an item with a real `verify_cmd` that is not marked manual,
  the confirmation is refused at write time with both routes: run the command, or `work_update(ref,
  verify_manual:true)` if it really is a manual check. Condition 2 reads the same rule at close time, so a
  confirmation recorded while the check was manual does not close the item once the marker is taken off.
- **`verify_manual` is explicit** (C345): a boolean on the item, set by `work_create` / `work_update`, default
  false. Nothing reads "manual" from the text of `verify_cmd`.
- **Not forced, not verified.** A confirmed close is an ordinary `status` transition, never a
  `forced_transition`. It always reads `Confirmed by <person>: “<quote>”` — in `work_get`, the brief, `work_history`
  (event kind `confirmed`), the close's success text, `/api/v1` and the dashboard — never Passed, ✓ or a runner's
  name. It is counted on its own: not in *closed without independent proof*, not as verified; `work_audit` lists it
  under `done-confirmed`, apart from `done-unverified` and `forced-closure`.

### Typed evidence: substitute and inherited

Work verified another way — a different command, or by the item that actually did it — could only close by
rewriting `verify_cmd`, which falsifies the plan, or by `force`. Since ops-feedback/3
([16-observations.md](16-observations.md) §3) every verification carries a **basis** saying what it observed:

| Basis | What it is | Who records it | Needs |
|---|---|---|---|
| `planned` | the item's own `verify_cmd`, run — the default, and every row before this | anyone; only an orchestrator's satisfies condition 2 (C344) | — |
| `substitute` | another command, run instead of the planned one | orchestrator, controller | `command`, `result_line`, `passed`, `reason` |
| `confirmed` | a person's word (above) | orchestrator, controller, human | `confirmed_by`, `quote` |
| `inherited` | another item's passed verification | orchestrator, controller | `by`, `reason` |

```
work_verify(ref, basis:"substitute", command:"…", result_line:"…", reason:"…")
work_verify(ref, basis:"inherited", by:"<ref>", reason:"…")
work_status(ref, to:"done", verify:{basis:"substitute", command, result_line, passed, reason} | {basis:"inherited", by, reason}, …)
```

- **The same forms on both write paths**, refused with nothing written when half given. No `basis` is `planned`, or
  `confirmed` when `confirmed_by` is given, exactly as before; a `reason` or `by` on planned or confirmed evidence is
  refused, as is a basis outside the four.
- **Never a worker, never a person at the dashboard.** A worker is refused with its route — `work_report(…,
  verify:"…", deviations:"<why not verify_cmd>")` — and hands back what it ran instead.
- **An inherited verification's source must hold**: it is `done`, and has a passed verification that its own
  condition 2 accepts on its own terms — never itself inherited — that **ran after the inheriting item was created**
  (decision 2026-12-04), so old evidence cannot close newer work. It is checked when the row is written and again
  when the guard runs, so a source reopened afterwards lends nothing. The row has no command; it is passed, run by the
  recording orchestrator, with the source in `inherited_from` and `Inherited from <ref> — <reason>` as its
  `result_line`.
- **`verify_cmd` is never rewritten.** The plan stays what was planned; the evidence says what was done.
- **Shown as what it is**: `Substitute: <command> — <reason>` and `Inherited from <ref> — <reason>` in `work_get`'s
  evidence line, the brief's LAST VERIFY, `work_history`, the close's success text, `/api/v1` and the dashboard. A
  substitute or inherited close is never counted as a planned pass: the row flag is `substitute` or `inherited` (not
  `⚠ no verify`), the honesty strip counts each apart, and `work_audit` lists them under `done-substitute` and
  `done-inherited`, beside `done-confirmed`.
- **Schema** (`20261204090000_TypedEvidence`): `verification.basis` (text, default `planned`), `reason`,
  `inherited_from` (an item); checks that a substitute has a command and a reason, an inherited one a source and a
  reason, a confirmation is `confirmed`, and a reason belongs to a deviation. Backfill: a row with `confirmed_by` is
  `confirmed`, every other `planned`.

Everything else in §3 is unchanged.

---

## 4. Deferral is a move, not a status

**There is no `deferred` status**, on purpose. `deferred` as a state is where work goes to disappear —
the corpus has 151 mentions of "Deferred" and a follow-up list nobody ever closed.

```
work_status(ref: "4.7", to: "deferred", target: <item ref | "backlog">, reason: "...")
```

In one transaction:

1. creates a **new open item** (`kind: followup`) under `target`, titled from the deferred item,
   carrying its `intent` and criteria, and named in the **target's** ref scope (m66): the deferred
   item's own ref when that is a name (not `3`, `2.3`, `F-07` or a legacy `3-d`) and free there; else
   the slug of its title (`RefSlug`, the one the `work_create` ref refusal suggests); else `-2`, `-3`, …
   of the first. No `-d` suffix: `3-d` told a human reading the backlog nothing;
2. links `new --derived_from--> 4.7`;
3. closes `4.7` as `done` with `resolution = 'obsolete'`, **bypassing the §3 conditions** — which is
   sound, because the work did not vanish, it moved;
4. writes a `deferred` event naming both.

**`target` is required.** Deferring to nowhere is the failure this whole mechanism exists to prevent,
so it is not expressible.

**`target: "backlog"` is the project-level backlog run** of the deferred item's project — never a
phase inside the item's run, which would hold that run open. It is, in order: an open run under the
project whose ref is `backlog`; else the one the server made before (title `Backlog — work deferred
out of the project's runs`); else a new run, created on first use with a `run_config` (empty
`serialization_key`, so a follow-up claims the tree it is worked in — §5), and a ref no item in the
project uses yet: `backlog`, else `<project>-backlog`, `<project>-backlog2`, …. The `OK` line's `Next`
names `work_next(scope:…)` with a ref that resolves to that run alone.

**A run that still holds an in-run `backlog` phase** (written before this change) stays closable. When
`work_status(<run>, "done")` finds that the run's only open child is that phase, the same
transaction, before the §3 conditions are read:

1. moves every open item of the phase to the project-level backlog run above. Each item keeps its ref
   if it is free there, else it is numbered `<ref>2`, `<ref>3`, …. Items move by id, so links and
   addressed notes follow them;
2. closes the emptied phase as `done` with `resolution = 'obsolete'`;
3. writes a `carried` event on the run, and the `OK` line names where each item went:
   `backlog carried 1 open item(s) to <run>/: 1.1-d`.

Any other open child still fails condition 3 as before, and the refusal rolls back the carry.

> **Changed 2026-10-22 (ws/12).** `target:"backlog"` created a `backlog` phase inside the item's run,
> and that phase then refused the run's close (`1 child item(s) still open: backlog`). The controller
> had to make a project-level run and move items by hand, and named it `backlog`, which then collided
> with `m0/backlog`. "backlog" now means the project-level run, and a run left holding an in-run
> backlog is carried out on close. A cancelled in-run `backlog` phase no longer makes the deferral
> collide (ws/5's edge): the deferral does not go into the run at all.

---

## 5. Claims and leases

`in_progress` means *someone is working on this right now*, and that claim must be falsifiable.

| | |
|---|---|
| **TTL** | 30 min default, from `workspace.settings`. |
| **Holder** | the session that took it; with no session, the agent name **and** the user (`holder_user_id`). OAuth users share role names, so a name alone would make user A's claim user B's. A claim with no user is the caller's only if the caller has no user either. |
| **Heartbeat** | any write by the claim holder extends it. No separate heartbeat call — a tool that needs a keep-alive gets forgotten. |
| **Expiry** | the lease lapses; the item stays `in_progress` but the claim shows expired. |
| **Sweep** | on any `work_brief`/`work_next`/`work_status`, expired claims are released with a `claim_expired` event. **The status is unchanged** (doc 16 §2): time changes leases, never facts. Revoking a session or releasing its name releases its claims the same way (`claim_revoked`, `claim_session_released`). |
| **Unattended** | derived, never stored: an item `in_progress` with no live claim. *Since* is when its last claim lapsed (its expiry, or its release if a revoke came first); its *last holder* is that claim's session. Nothing returns it to `ready` on its own — only an actor moves it. `work_get`, `work_tree` and the board flag it (`unattended 2h, was wk-a`), the dashboard's Working now shows it, and `work_next` and the brief's NEXT offer it as *resume or take over*, above and apart from the `ready` frontier. |
| **Take-over** | a new claim on an unattended item by another holder is journalled `claim_taken_over` (payload `previous_holder`, `lapsed_at`); by the same holder, `claim_resumed`. A first claim stays `claim_acquired`. |
| **Surfacing** | lapsed leases are the **top-ranked** attention source (doc 06 §5), folded into **one line per run**: one lease reads as before (`1.2 claim by X expired 1h ago — work_status(…) to retake it`, with its tree); several read as the count and the oldest, with `work_next(scope:"<run>")`, which lists them, and the retake of the oldest. An unattended item is not repeated as stale in-progress. |

Two Postgres guarantees from U1 carry this, and both are tested in **both directions**:

- `claim_one_live_per_item` — one live claim per item;
- `claim_one_writer_per_tree` — one live **write** claim per working tree (`serialization_key`,
  scoped to its workspace, and a path to its user as well: a path names a folder on one person's
  machine, so user A's claim on `p:/projects/x` does not block user B on theirs, and still blocks A's
  other sessions. A name — a branch, the ref-scope fallback — blocks across users in the workspace; a
  path claim with no user is the workspace's — doc 02 §10).

That second is the parallel-orchestrator rule: **two units in different worktrees proceed
concurrently, even in one run; two sharing a working tree do not.** Read-only claims (recon) do not
take the lock.

> This is the machine answer to `/workman:agents`'s *"a parked agent is indistinguishable from a busy
> one"*. A parked agent stops writing, its lease lapses, and the store says so.

---

## 6. What U4 must test — and in both directions

The refusal tests are easy and they are only half the job. A guard that refuses *everything* passes
every one of them, so each needs its permissive twin:

| Refuses | Must still allow |
|---|---|
| `done` with an unchecked criterion | `done` once it is checked |
| `done` on worker-only verification | `done` on an orchestrator verification |
| `done` with an open child | `done` once the child closes |
| `done` with an open blocker finding | `done` once the finding is closed **or deferred** |
| `in_progress` while another writer holds the tree | `in_progress` on a different tree — another run's key, or another `tree:` in the same run |
| `ready` while a blocker is open | `ready` the moment the blocker closes |
| deferral without a `target` | deferral **with** one, which creates a real open item |

Plus, and these are the ones that catch a guard that over-corrects:

- [ ] **`force: true` succeeds and writes a `forced_transition` event that `work_audit` reports.**
      A `force` that silently succeeds is worse than no override at all.
- [ ] **The refusal message lists ALL unmet conditions**, not the first — seed an item failing three
      and assert three `→` lines.
- [ ] **Every refusal contains a callable line.** One regex over every refusal the guard can emit.
      This is doc 04 §3 as a test rather than an intention.
- [ ] **A deferred item's replacement is open, and `work_next` returns it.** Deferral that produces
      an item nobody will ever see is the original failure wearing a schema.

**Red-check each**: confirm it fails with the guard removed, restore, confirm green.
