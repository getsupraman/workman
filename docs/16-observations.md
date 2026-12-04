# 16 — Observations: the store says what happened

> Written 2026-12-04 for the run `ops-feedback`, against server 3.3.0. This is the model every unit of
> that run implements and every review of it checks against (binding rule C530). Sections 2–7 say what
> changes and in which files; section 1 is the rule they all follow.

Operations feedback from a team using Workman with several agent sessions came back with one symptom:
their orchestrator re-presented finished work. Behind it were seven requests, W1–W7. Each is a place
where the store stops matching what happened, or where the truth cannot be written down honestly.
They are one problem, so they get one rule.

---

## 1. The rule

> **An item's state changes only through an observation recorded by an accountable actor. Every
> observation is kept and shown as what it is — including the ones that deviate from the plan and the
> ones that were refused.**

State changes from exactly three sources:

| Source | What it may change | Example |
|---|---|---|
| **An actor records an observation** | the item's facts: status, evidence, criteria, notes | `work_status(ref, "done", verify:{…})`, `work_verify`, `work_note` |
| **Time passes** | leases, and nothing else | the lease sweep releases a claim nobody renewed |
| **A view projects state** | nothing | `work_brief`, `work_agenda`, the attention block, the dashboard |

So:

1. **Actors change facts.** A status, a verification, a tick, a reason: each was observed by someone
   the journal can name (a session, a role, a user). Nothing else writes one.
2. **Time changes only leases.** A lease is a promise about *who is working now*; it can lapse. What
   was done, and how far it got, cannot lapse. A timer that moves a status is the store inventing an
   observation nobody made.
3. **Views never lose information.** A view may rank, group and shorten, but every truncation says
   how much it left out and gives the exact call that returns the rest.

And "shown as what it is" means a deviation is recorded as a deviation, not dressed as the plan: a
close on other evidence says so (§3), a refused write leaves a mark (§4), a wait is a wait (§7). The
alternative — rewriting the plan to match, or reaching for `force` — is how doc 07's lesson fails: *a
guard that cannot be satisfied honestly is worse than no guard*.

Each section below is one corollary, with its mechanism, what changes in code, and what must not
change.

---

## 2. Leases, not facts (W7)

**Today.** `server/Workman.Core/Writing/Housekeeping.cs` `SweepAsync` releases every expired claim
*and* sets an `in_progress` item to `ready` in the same statement, journalling `claim_expired` with the
summary "claim by X expired — returned to ready". Two other paths do the same when a session ends:
revoking a session (`SessionStore.Tokens.cs`, `release_reason = 'revoked'`, event `claim_revoked`) and
releasing a session's name (`SessionStore.Release.cs`, `release_reason = 'session_released'`). The
item then looks never started, `work_next` hands it out again as fresh work, and a finished unit is
re-presented. `Transitions.cs` `ClosesAfterLapse` exists only to undo the damage: it lets a started
item close from `ready` (doc 07 §2, "Changed 2026-10-26 (lease-ready)").

**New.**

- **The sweep releases the lease and journals `claim_expired`; the status is unchanged.** The item
  stays `in_progress`. The same holds when a claim is released because its session was revoked or its
  name released: the lease goes, the fact stays.
- **"Unattended since …" is derived, never stored**: an item is unattended when it is `in_progress`
  and has no live claim; "since" is the release time of its last claim, and the last holder is that
  claim's session. No column, no new status.
- **An unattended item never returns to `ready` on its own.** There is no timeout (decision,
  2026-12-04). Only an actor moves it: back to `ready` or `open`, to `blocked`, to `review`, or on to
  `done`.
- **`work_next` and the brief's NEXT** offer an unattended item as *resume or take over*, with its
  last holder and how long ago the lease lapsed — never as fresh work, and never mixed into the
  frontier of `ready` items.
- **Attention** folds expired leases and unattended items into **one line per run** (count, oldest,
  the call that lists them) instead of one line per claim.
- **A new claim on an unattended item by another session is a take-over**, journalled as such (the
  previous holder and when its lease lapsed). By the same session it is a resume.
- **`ClosesAfterLapse`** is no longer needed for new lapses — a lapsed item is still `in_progress` and
  closes from there. Keep it for items the sweep already returned to `ready` before the upgrade, so
  those still close as doc 07 §2 says.

**Must not change.** Delegated claims (doc 11, "Claims for delegated work"): the lease of 1–480
minutes, `for_session`, renewal by either session, and the claim's release when the named session is
revoked or released — only the status reset that rides along with that release goes. The tree rules:
`claim_one_live_per_item` and `claim_one_session_per_tree` (one session per working tree). The
expired-lease attention line still names the tree to retake with.

---

## 3. Typed evidence (W2)

**Today.** Condition 2 of the done guard (`server/Workman.Core/Writing/DoneGuard.cs`, `Verification`,
from line 163) needs a passed verification with `run_by = orchestrator`, and when both the item's
`verify_cmd` and the verification's `command` are present they must match. Work that was verified
another way — a different command, or by the item that actually did it — can only close by rewriting
`verify_cmd`, which falsifies the plan, or by `force`. 3.3.0 added one honest deviation: a person's
confirmation (`confirmed_by`, `quote`; `WorkWriter.Evidence.cs` `ConfirmAsync`, `Rendering/Confirmed.cs`,
migration `HumanConfirmation`), allowed only on an item marked `verify_manual` or with no `verify_cmd`
(C343, C345; doc 07 §3, "Confirmation by a person").

**New.** Every verification carries a **basis**, saying what it observed:

| Basis | What it is | Who may record it | Needs |
|---|---|---|---|
| `planned` | the item's own `verify_cmd`, run | orchestrator, controller, human (a worker's is recorded but does not satisfy condition 2, as today) | — |
| `substitute` | another command, run instead of the planned one | orchestrator, controller — never a worker | `command`, `result_line`, `passed`, a `reason` |
| `confirmed` | a person's word | as in 3.3.0 | `confirmed_by`, `quote`, as in 3.3.0 |
| `inherited` | `by:"<ref>"`: another item that is `done` with its own passed verification | orchestrator, controller — never a worker | `by`, a `reason` |

- **An inherited verification must have run after the inheriting item was created** (decision,
  2026-12-04), so old evidence cannot close newer work. The source must be `done`, and its own passed
  verification must be one condition 2 accepts on its own terms (not itself inherited from something
  older than the inheriting item).
- **One guard rule.** Condition 2 passes on a passed verification whose basis is allowed for this item
  and this caller's role. The 3.3.0 rule for `confirmed` stays exactly as it is (only `verify_manual`
  or no `verify_cmd`). `planned` keeps today's command match when both commands are present.
- **Both write paths.** `work_verify(ref, …, basis:, reason:, by:)` and the one-call
  `work_status(ref, "done", verify:{…})` take the same forms. The one-call close's extra rule — a
  `verify.command` other than the item's `verify_cmd` refuses — stays for `planned`; a `substitute`
  says so explicitly instead.
- **`verify_cmd` is never rewritten** by any of these paths. The plan stays what was planned; the
  evidence says what was done.
- **Shown as what it is.** The honesty tile, `work_audit` (its `done-confirmed` section generalises to
  one section per non-planned basis), the `work_get` evidence line and `work_history` print the basis:
  `Substitute: <command> — <reason>`, `Inherited from <ref> — <reason>`. A substitute or inherited pass
  is never counted as a planned pass.
- **Migration**, additive: `basis`, `reason` and `inherited_from` (an item id) on `verification`, with
  check constraints that a substitute has a command and a reason, and an inherited one a source and a
  reason. Backfill: rows with `confirmed_by` set are `confirmed`, every other row `planned`.

**Must not change.** `planned` and `confirmed` behave exactly as in 3.3.0. The other four done
conditions and `force` are untouched. A worker still cannot record evidence that satisfies condition 2
(C344).

---

## 4. Refusals journalled (W4)

**Today.** "A refusal writes nothing" (doc 07 §3, the one-call close; doc 01 around line 310). That
is right for the refused write, and it leaves a gap: how often closes fail, and why, cannot be
measured, and a refusal an agent then works around leaves no trace.

**New.** A refusal is itself an observation: the store's sign that an actor's belief differs from the
record.

- After the refused transaction rolls back, a **separate, minimal event** `refused` is written in its
  own transaction: the tool, the target ref, the actor, session and role, and the reason codes (one per
  unmet condition). **No copy of the payload** — no command, no quote, no text the caller sent.
- **Identical refusals collapse.** The same actor, the same item, the same tool and the same reason
  codes within a short window (10 minutes from the first) update one event's count and last time instead of
  writing another. The count lives beside the event, in `refusal_tally` (doc 02 §12d): the event stays
  append-only like every other, and the tally is a counter keyed by its seq.
- **Shown** in `work_history` (marked as a refusal, with its count) and as counts per reason code in
  `work_audit`. **Not** in attention: a refusal already told its caller everything. Nor is it activity: a
  project's or run's last activity, and staleness, leave refusals out — an item whose closes keep being refused
  does not look worked on.

**Must not change.** The refused write itself still writes nothing — no verification, no tick, no
status event. A failure to journal the refusal never changes the refusal the caller gets back, and is
never retried in the caller's path.

---

## 5. One paging contract (W1)

**Today.** Views cut lists in different ways. `work_agenda` caps each section at 20
(`server/Workman.Core/Board/BoardReader.Agenda.cs`, `AgendaSectionCap`) and ends it with "… n more",
with no way to get the rest. Attention prints "+n more — read <uri> with ReadMcpResourceTool"
(`server/Workman.Core/Rendering/Attention.cs`, line 103). Search (`work_search`) and threads already
take a `limit` and page.

**New.** One contract for agenda sections, attention, threads and search:

- the default size stays what each view uses today;
- `limit` up to 200;
- the **total** is always printed;
- when the list is truncated, the last line is **the exact call that returns the rest**, with its
  arguments filled in;
- an agenda section that spans several runs shows the count per run.

A view is a projection: it may shorten, never lose (§1).

**Must not change.** The default output of a list that is not truncated, byte for byte. The
100-column rule (doc 06 §1).

---

## 6. Identity on every naming path (W5)

**Today.** One reality should be one record, and one ref one item. 3.3.0 guards a qualified-name
collision only on `work_create` (`WorkWriter.Structure.cs`, `QualifiedClashAsync`; CHANGELOG 3.3.0):
an item whose qualified path would name two items is refused. Every other path that names an item can
still create the ambiguity, and nothing warns when the same work is created twice under two titles.

**New.**

- **(a) A similar-title hint on `work_create`.** After the write, a non-blocking line names open items
  in the same project whose titles are similar (`pg_trgm`, which the schema already loads). It is a
  hint, never a refusal: two items may honestly have similar titles.
- **(b) The collision guard on every path that names an item:** `work_import`, `work_move` /
  reparenting, and a ref rename through `work_update`. The same refusal and the same free ref
  suggestion as `work_create`.
- **(c) Unambiguous links.** `/r/<full ref>` (`server/Workman.Api/App/RefLinks.cs`) resolves to
  exactly one item or says which ones it could mean.
- **(d) Qualified refs in attention.** The remaining bare refs — the blocker-finding line ("… against
  X") and the due-soon-blocked line's list of blockers, both built in
  `server/Workman.Core/Board/BoardReader.cs` — are printed run-qualified when outside the reader's run,
  as the rest of attention already is.

**Not.** Project-wide unique refs. Run-local numeric refs (`2.3`, `F-07`) stay; a qualified ref is
what makes them unique.

---

## 7. Waiting as state (W6)

**Today.** To say "this waits on X until a date", an orchestrator creates a second item of kind
`wait`, links it with `blocks`, and dates it. A `wait` cannot sit directly under a project: its
`item_kind.allowed_parent_kinds` (`Domain/Tree.cs`, `ItemKind.AllowedParentKinds`; seeded `{run,phase,task}`
by migration `WaitKind`) does not list `project`, and the shared parent-kind check (`WorkWriter.Structure.cs`, `ParentKindRefusalAsync`, from
line 742) refuses it. Waiting is real state that the store can only express as a workaround.

**New.**

- `work_status(ref, "blocked", reason:"<what it waits on>", follow_up:"<date or datetime>")` stores
  the reason and the **chase date**, read in the workspace's timezone.
- The **agenda** lists blocked items by `follow_up`, overdue first. `work_next` and *Needs you →
  waiting* show them with the date.
- **Leaving `blocked`** by any move clears `follow_up`.
- The **`wait` kind stays**, for an external event that several items depend on, and may now sit
  directly under a project (its `allowed_parent_kinds` gains `project`).

**Must not change.** Closing a `wait` with a reason and no verification. Every other parent-kind rule.

---

## 8. Beyond W1–W7

The rule carries further than the seven requests that produced it:

- **Mirroring state from another system** (a ticket closed elsewhere, a deploy another tool verified)
  becomes visible as `substitute` or `inherited` evidence with a reason, instead of a forced close or a
  rewritten `verify_cmd`.
- **Recurring work** is a new observation per occurrence — a new item or a new verification each time —
  never a status that resets itself on a timer.
- **Anything that changes a fact on its own** is a defect against §1: if a timer, a sweep or a view
  writes a status, it belongs in a lease, a projection or an actor's call instead.

See also: [07-guards.md](07-guards.md) (the done conditions and leases this changes),
[11-sessions.md](11-sessions.md) (sessions and delegated claims),
[01-mcp-surface.md](01-mcp-surface.md) (the tools).
