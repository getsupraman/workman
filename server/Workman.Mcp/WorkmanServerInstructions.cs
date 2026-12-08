namespace Workman.Mcp;

/// <summary>
/// <c>docs/05-server-instructions.md</c>, verbatim. Measured (PROBE Q0) to reach the model
/// in full, once per registered server, on every turn — the most expensive 40 lines in the product
/// and the only channel that works before the agent has called anything. Edit the document, not this
/// string, and re-measure the line count: <see cref="LineBudget"/> is asserted by a test.
/// </summary>
public static class WorkmanServerInstructions
{
    public const int LineBudget = 40;

    public const string Text =
        """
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
        """;
}
