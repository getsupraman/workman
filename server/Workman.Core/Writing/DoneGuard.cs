using Workman.Core.Domain;
using Workman.Core.Rendering;

namespace Workman.Core.Writing;

public sealed record CriterionFact(int Seq, string Text, bool Checked);

/// <param name="ConfirmedBy">A confirmation by a person (mcp-fit/4): a human row carrying the person's name and words.</param>
/// <param name="Basis">What the row observed (doc 16 §3); every row written before it is planned or confirmed.</param>
/// <param name="Reason">Why a substitute or inherited verification stands in for the planned one.</param>
/// <param name="SourceHolds">
/// For an inherited row: its source is done, with a passed verification condition 2 accepts on the source's own terms,
/// run after this item was created — read when the facts are gathered, so a reopened source no longer lends its pass.
/// </param>
public sealed record VerificationFact(
    bool Passed,
    string? Command,
    VerifyRunner RunBy,
    string? ConfirmedBy = null,
    EvidenceBasis Basis = EvidenceBasis.Planned,
    string? Reason = null,
    bool SourceHolds = false)
{
    public bool Confirmation => ConfirmedBy is { Length: > 0 };
}

public sealed record BlockerFact(string Ref, string Title);

/// <summary>An open finding somewhere in a run's or phase's subtree, at any severity and depth.</summary>
public sealed record FindingFact(string Ref, string Title, string? Severity);

/// <summary>
/// Everything doc 07 §3 reads, gathered in one round trip. It is one record rather than five queries
/// interleaved with five checks because the refusal has to list <b>every</b> unmet condition at once
/// (doc 06 §6): a guard that returns at the first failure costs three round trips to find three
/// problems and teaches an agent to reach for <c>force</c>.
/// </summary>
public sealed record DoneFacts(
    string Ref,
    string Kind,
    string? VerifyCmd,
    bool RequiresVerify,
    bool RequiresCommit,
    bool HasCommit,
    IReadOnlyList<CriterionFact> Criteria,
    IReadOnlyList<VerificationFact> Verifications,
    IReadOnlyList<string> OpenChildren,
    IReadOnlyList<BlockerFact> Blockers,
    IReadOnlyList<FindingFact>? SubtreeFindings = null,
    bool VerifyManual = false)
{
    /// <summary>
    /// Whether a confirmation by a person can stand for condition 2: only when there is no command to run, or the
    /// command is explicitly marked manual (C343, C345 — never read from the text of <see cref="VerifyCmd"/>).
    /// </summary>
    public bool Confirmable => VerifyManual || string.IsNullOrWhiteSpace(VerifyCmd);
}

/// <summary>
/// The five conditions of doc 07 §3, as a pure function of the facts. No database here, so the
/// wording and the completeness of a refusal are unit-testable without a container.
/// </summary>
public static class DoneGuard
{
    /// <summary>How many of a repeating condition are spelled out before the rest are counted.</summary>
    private const int Listed = 3;

    public static IReadOnlyList<Unmet> Evaluate(DoneFacts facts)
    {
        var unmet = new List<Unmet>();

        Criteria(facts, unmet);
        Verification(facts, unmet);
        Children(facts, unmet);
        Blockers(facts, unmet);
        Commit(facts, unmet);
        SubtreeFindings(facts, unmet);

        return unmet;
    }

    /// <summary>
    /// The success line of a task close over open non-blocker findings: the close goes through, but
    /// the findings are named with the two calls that resolve them, so they are not left behind
    /// silently. Empty when there are none.
    /// </summary>
    public static IReadOnlyList<string> OpenFindingsNotice(string reference, IReadOnlyList<BlockerFact> findings)
    {
        if (findings.Count == 0)
        {
            return [];
        }

        var lines = new List<string>
        {
            $"    findings  {findings.Count} open under {reference} — they do not hold this close, and "
            + "nothing closes them for you:",
        };

        lines.AddRange(findings.Take(Listed).Select(f => $"              {f.Ref}  {Glyph.Flat(f.Title)}"));

        if (findings.Count > Listed)
        {
            lines.Add($"              and {findings.Count - Listed} more — work_threads(scope:\"{reference}\", "
                      + "include:\"findings\")");
        }

        var first = findings[0].Ref;
        lines.Add($"              → work_status(ref:\"{first}\", to:\"done\", commit:\"…\")");
        lines.Add($"              → work_status(ref:\"{first}\", to:\"deferred\", target:\"backlog\", reason:\"…\")");

        return lines;
    }

    /// <summary>
    /// Condition 6 — a run or phase closed over open findings. A task may close past a minor finding
    /// (condition 4 holds it only at blocker severity), but the run is where they would otherwise be
    /// forgotten: every open finding in the subtree holds it, whatever its severity or depth.
    /// </summary>
    private static void SubtreeFindings(DoneFacts facts, List<Unmet> unmet)
    {
        var findings = facts.SubtreeFindings ?? [];

        foreach (var finding in findings.Take(Listed))
        {
            var severity = finding.Severity is { Length: > 0 } s ? $" ({s})" : string.Empty;

            unmet.Add(new Unmet(
                $"finding {finding.Ref}{severity} \"{Glyph.Flat(finding.Title)}\" is open under {facts.Ref}",
                [
                    $"work_status(ref:\"{finding.Ref}\", to:\"done\", commit:\"<sha>\")",
                    $"work_status(ref:\"{finding.Ref}\", to:\"cancelled\", reason:\"…\")",
                    $"work_status(ref:\"{finding.Ref}\", to:\"deferred\", target:\"backlog\", reason:\"…\") "
                    + $"moves it out of {facts.Ref}",
                ]) { Code = RefusalCodes.FindingsOpen });
        }

        if (findings.Count > Listed)
        {
            unmet.Add(new Unmet(
                $"{findings.Count - Listed} further findings are open under {facts.Ref}",
                $"work_threads(scope:\"{facts.Ref}\", include:\"findings\")") { Code = RefusalCodes.FindingsOpen });
        }
    }

    /// <summary>Condition 1 — the 424 unchecked boxes in runs whose ledgers declared them finished.</summary>
    private static void Criteria(DoneFacts facts, List<Unmet> unmet)
    {
        var open = facts.Criteria.Where(c => !c.Checked).ToList();

        foreach (var criterion in open.Take(Listed))
        {
            var tick = $"work_update(ref:\"{facts.Ref}\", criteria:[{{id:\"c{criterion.Seq}\", "
                       + "checked:true, evidence:\"…\"}])";

            unmet.Add(new Unmet(
                $"criterion c{criterion.Seq} \"{Glyph.Flat(criterion.Text)}\" unchecked",
                criterion == open[0]
                    ? [tick, OneCall(facts, $"criteria:[{{id:\"c{criterion.Seq}\", checked:true, evidence:\"…\"}}]")]
                    : [tick]) { Code = RefusalCodes.CriteriaUnchecked });
        }

        if (open.Count > Listed)
        {
            unmet.Add(new Unmet(
                $"{open.Count - Listed} further criteria are unchecked",
                $"work_get(refs:[\"{facts.Ref}\"]) lists every one with its number") { Code = RefusalCodes.CriteriaUnchecked });
        }
    }

    /// <summary>
    /// Condition 2. <c>run_by = 'orchestrator'</c> is the essential half; command matching applies
    /// only when both commands are present, because <c>verification.command</c> is nullable and the
    /// corpus records the result far more often than the command (doc 07 §3, 2026-09-20).
    /// </summary>
    private static void Verification(DoneFacts facts, List<Unmet> unmet)
    {
        if (!facts.RequiresVerify)
        {
            return;
        }

        var route =
            $"work_verify(ref:\"{facts.Ref}\", command:\"{(string.IsNullOrWhiteSpace(facts.VerifyCmd) ? "…" : facts.VerifyCmd)}\", "
            + "result_line:\"…\", run_by:\"orchestrator\")";

        var passed = facts.Verifications.Where(v => v.Passed).ToList();

        // doc 16 §3: one rule — a passed verification whose basis is allowed for this item. Substitute and inherited
        // rows are written only by an orchestrator or a controller, so their run_by is checked as a planned one's is.
        if (passed.Exists(v => Stands(v, facts.VerifyCmd, facts.Confirmable) && v.Basis is not EvidenceBasis.Planned
                               and not EvidenceBasis.Confirmed))
        {
            return;
        }

        var byOrchestrator = passed
            .Where(v => v.RunBy == VerifyRunner.Orchestrator && v.Basis == EvidenceBasis.Planned)
            .ToList();

        if (byOrchestrator.Count == 0 && facts.Confirmable && passed.Any(v => v.Confirmation))
        {
            return;
        }

        if (byOrchestrator.Count == 0)
        {
            var have = passed.Count == 0
                ? "none recorded"
                : $"{passed.Count} recorded, none of them run by the orchestrator";

            unmet.Add(new Unmet(
                $"no verification with run_by=orchestrator ({have})",
                facts.Confirmable
                    ? [route, OneCall(facts, "verify:{command:\"…\", result_line:\"…\", passed:true}"), ConfirmRoute(facts)]
                    : [route, OneCall(facts, "verify:{command:\"…\", result_line:\"…\", passed:true}")]) { Code = RefusalCodes.VerificationMissing });
            return;
        }

        if (facts.VerifyCmd is not { Length: > 0 } expected)
        {
            return;
        }

        var mismatched = byOrchestrator
            .Where(v => v.Command is { Length: > 0 })
            .ToList();

        if (mismatched.Count == byOrchestrator.Count
            && mismatched.TrueForAll(v => !Same(v.Command!, expected)))
        {
            unmet.Add(new Unmet(
                $"the orchestrator verification ran \"{Glyph.Flat(mismatched[0].Command)}\", "
                + $"not this item's verify_cmd \"{Glyph.Flat(expected)}\"",
                route) { Code = RefusalCodes.VerificationMismatch });
        }
    }

    /// <summary>
    /// Whether one passed row stands on its own for an item with this <paramref name="verifyCmd"/>: a planned run by the
    /// orchestrator of that command (or of no recorded command), a substitute run by the orchestrator with its reason, a
    /// person's confirmation where one is allowed, an inherited row whose source still holds. It is condition 2 for one
    /// row, and what an inheritance asks of its source's own verification — where an inherited row never qualifies.
    /// </summary>
    public static bool Stands(VerificationFact v, string? verifyCmd, bool confirmable) => v.Passed && v.Basis switch
    {
        EvidenceBasis.Planned => v.RunBy == VerifyRunner.Orchestrator
                                 && (verifyCmd is not { Length: > 0 } || v.Command is not { Length: > 0 }
                                     || Same(v.Command, verifyCmd)),
        EvidenceBasis.Substitute => v.RunBy == VerifyRunner.Orchestrator && v.Reason is { Length: > 0 },
        EvidenceBasis.Confirmed => v.Confirmation && confirmable,
        EvidenceBasis.Inherited => v.RunBy == VerifyRunner.Orchestrator && v.Reason is { Length: > 0 } && v.SourceHolds,
        _ => false,
    };

    /// <summary>Condition 3 — a phase closed over unfinished tasks.</summary>
    private static void Children(DoneFacts facts, List<Unmet> unmet)
    {
        if (facts.OpenChildren.Count == 0)
        {
            return;
        }

        var shown = string.Join(", ", facts.OpenChildren.Take(Listed));
        var hidden = facts.OpenChildren.Count - Listed;

        unmet.Add(new Unmet(
            $"{facts.OpenChildren.Count} child item(s) still open: {shown}"
            + (hidden > 0 ? $" +{hidden} more" : string.Empty),
            [
                $"work_status(ref:\"{facts.OpenChildren[0]}\", to:\"done\")",
                $"work_tree(scope:\"{facts.Ref}\", status:\"open,ready,in_progress,blocked,review\")",
            ]) { Code = RefusalCodes.ChildrenOpen });
    }

    /// <summary>Condition 4 — gate blockers dissolved into prose.</summary>
    private static void Blockers(DoneFacts facts, List<Unmet> unmet)
    {
        foreach (var blocker in facts.Blockers.Take(Listed))
        {
            unmet.Add(new Unmet(
                $"finding {blocker.Ref} (BLOCKER) targets {facts.Ref} and is open",
                [
                    $"work_status(ref:\"{blocker.Ref}\", to:\"done\")",
                    $"work_status(ref:\"{blocker.Ref}\", to:\"deferred\", target:\"backlog\", reason:\"…\")",
                ]) { Code = RefusalCodes.BlockerOpen });
        }

        if (facts.Blockers.Count > Listed)
        {
            unmet.Add(new Unmet(
                $"{facts.Blockers.Count - Listed} further blocker findings target {facts.Ref}",
                $"work_threads(scope:\"{facts.Ref}\", include:\"findings\")") { Code = RefusalCodes.BlockerOpen });
        }
    }

    /// <summary>Condition 5 — "every accepted task ends in a commit", for the kinds that say so.</summary>
    private static void Commit(DoneFacts facts, List<Unmet> unmet)
    {
        if (!facts.RequiresCommit || facts.HasCommit)
        {
            return;
        }

        unmet.Add(new Unmet(
            $"no commit artifact recorded, and kind \"{facts.Kind}\" requires one",
            $"work_status(ref:\"{facts.Ref}\", to:\"done\", commit:\"<sha>\")") { Code = RefusalCodes.CommitMissing });
    }

    /// <summary>
    /// The one-call close, named beside the multi-call route: the evidence and the move in one
    /// transaction, checked by the same five conditions on the result.
    /// </summary>
    private static string OneCall(DoneFacts facts, string evidence)
        => $"work_status(ref:\"{facts.Ref}\", to:\"done\", {evidence}) does it in the same call as the close";

    /// <summary>The route for an item a person's word can close: its check is manual, or there is no command.</summary>
    private static string ConfirmRoute(DoneFacts facts)
        => $"work_verify(ref:\"{facts.Ref}\", confirmed_by:\"<person>\", quote:\"<their words>\") if a person "
           + (facts.VerifyManual ? "made this manual check" : "confirmed it");

    private static bool Same(string left, string right)
        => string.Equals(Glyph.Flat(left), Glyph.Flat(right), StringComparison.OrdinalIgnoreCase);
}
