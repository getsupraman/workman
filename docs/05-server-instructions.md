# 05 — `ServerInstructions`: the exact text

> **Measured ([`PROBE.md`](PROBE.md) Q0):** this text reaches the model in full, under
> `# MCP Server Instructions` / `## workman`, untruncated, **once per registered server**.
> It is in context for **every turn of every session**. It is the most expensive 40 lines in the
> product and the only channel that works before the agent has called anything.

## The budget

**≤ 40 lines.** It carries only what a tool description cannot: the **loop**, the **contract**, and
the **role**. It must never restate the tool list or an argument schema — `tools/list` already
carries those, and a duplicated schema is the thing that rots first.

Two rules, both learned the hard way in this repo:

- **Every prohibition ships with its route.** A rule demanding a capability the agent lacks is a trap
  the author set for themselves (`/workman:agents`). "Don't close without evidence" is useless; "closing
  needs `work_verify` first" is a route.
- **State the role.** Because `[Authorize]` *hides* a tool rather than refusing it (measured), a
  worker gets no error explaining what it may not do — the tool simply is not there. Without a line
  saying so, it hunts for something that does not exist from where it stands.

## The text

```text
Workman is the work tracker for this session: projects, runs, tasks, findings, follow-ups and
assumptions, with their evidence and history. It replaces PLAN.md / LEDGER.md: write here.

THE LOOP — everything else is a detour off this spine:
  work_brief  ->  work_next  ->  work_status(in_progress)  ->  do the work
              ->  work_status(done, verify:{...}, criteria:[...])  ->  work_next
  A lapsed lease leaves an item in_progress, unattended: work_next offers it to resume or take
  over. Waiting on the outside: work_status(ref, "blocked", reason:, follow_up:"<chase date>").

START EVERY SESSION WITH work_brief: goal, where you are, the literal next action, the rules
that bind you, open assumptions, notes to you. Never stale; on an empty server it says how.

CLOSING IS GUARDED, AND THE REFUSAL TELLS YOU WHAT IS MISSING:
  work_status(ref, "done") is refused unless every done-criterion is checked, a verification
  exists that YOU ran (not a worker's), no child is open and no blocker finding targets it.
  One call closes: verify:{command, result_line, passed} and criteria:[{id, checked}] go with
  the move; a refusal writes nothing and names the fix. verify basis says what you observed:
  planned (its verify_cmd) | substitute (another command, reason:) | inherited (by:<done ref>,
  reason:) | confirmed (a person's word: work_verify(ref, confirmed_by, quote), only on a check
  marked verify_manual:true or with no verify_cmd). Never force:true; never edit verify_cmd.
  Deferring is a MOVE: work_status(ref, "deferred", target:, reason:) opens an item elsewhere.

READ THE `attention` BLOCK at the end of every result: expired claims, assumptions past their
revisit point, notes addressed to an item you are about to brief (read one without briefing:
work_note(acknowledge:"<ref>")). Ignoring it is how a run ends with 84% of its boxes open.
A cut list prints its total and ends in "More: <call>": that exact call returns the rest.

REFS inside a run are numbers — `2.3`, `F-07`; from another run, qualify: `entity-store/2.3`.
Under a project they are names: give work_create a short kebab ref. Never invent a ref; get it
from work_next, work_tree or work_search. To a human, link its short ref as
`[short-ref](<base>/r/<full ref>)`, <base> from the `web` lines; in notes, intents, criteria
and reports write bare refs, never URLs.

YOUR ROLE hides the tools it lacks, so a tool you cannot find is usually not yours. Workers
report and verify; orchestrators judge, close, commit. Need one? Say so — do not work around it.

DO NOT: create a task without a verification command that could actually fail; record a status
you did not verify yourself; re-read a document work_brief gave you; paste code or diffs into a
note — store the commit sha and the file path. NEVER run `claude mcp get/list` or start a claude
process to check Workman: a token-less check blocks every agent's Workman tools for 15 minutes.
```

**Measured: 40 lines, 33 non-blank, ~735 tokens, widest line 96 chars.** Exactly at the 40-line
budget, with no room to grow — and re-measured on every change, because a budget nobody measures is a
wish.

## Why each block is there

| Block | Earns its place because |
|---|---|
| What this is + *"do not write those files"* | Without it the agent writes `LEDGER.md` **and** uses the tools, and the two disagree — the exact failure mode being replaced. |
| The loop | The spine in two lines, ending in the one-call close: `work_status(done)` carrying its own `verify` and `criteria`, so an honest close costs one call rather than four. Turns a flat list into a workflow, which no single tool description can do. Two lines under it name the two states an agent otherwise misreads: an `in_progress` item whose lease lapsed is *unattended*, offered by `work_next` to resume or take over rather than started over (doc 16 §2), and a wait on the outside is `blocked` with a `follow_up` chase date, not a second item (doc 16 §7). |
| Start with `work_brief` | The single highest-value habit. Makes cold start and post-compaction recovery the same action. |
| The closure guard | The forced-closure contract, stated **before** the agent hits it, plus the promise that the refusal is actionable — so a refusal reads as guidance rather than as a wall. It names the one-call close's two arguments, and the only honest close on a person's word: `work_verify(ref, confirmed_by, quote)` on a check marked `verify_manual` or an item with no `verify_cmd`, never `force` — an MCP-only client has no skill to learn that from. Since 3.4.0 it names the evidence `basis` — `planned`, `substitute` with its `reason`, `inherited` with `by` and its `reason`, `confirmed` — so a close on other evidence says what it is instead of rewriting `verify_cmd` or reaching for `force` (doc 16 §3). |
| Deferral is a move | The one rule an agent would otherwise route around by inventing a "deferred" status. |
| The attention block | It is the nag channel; if it is not read, it does not exist. Names `work_note(acknowledge:)` as the route for a note read without briefing, so a reviewer does not consume it. Cites the measured 84% figure because a number persuades where an adjective does not. Its last line is the paging contract (doc 16 §5): a cut list prints its total and a `More:` line whose call, as printed, returns the rest — so a long list is read to its end, not mistaken for the whole. |
| Refs | Prevents invented refs, which is the most likely wrong call in a cold start, and names how a ref reaches a human: a readable name, linked through the `web` base, never a bare number. |
| Role | Forced by the probe: hidden tools produce no error, so only this text can explain the silence. |
| DO NOT | Four failure modes the corpus shows repeatedly, each phrased as a rule with a route. |

## How it gets tested

Doc 04's acceptance check #1: a cold-start session, no skill loaded, one sentence of intent, driving
a seeded project to a closed task. **Every wrong call is a defect against this text**, and is fixed
here rather than papered over in a tool description. The line count is re-measured each time it
changes; if it needs to exceed 40, something in it is doing a tool description's job.
