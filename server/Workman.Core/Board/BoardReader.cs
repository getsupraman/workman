using Workman.Core.Domain;
using Workman.Core.Queries;
using Workman.Core.Rendering;
using Workman.Core.Writing;

namespace Workman.Core.Board;

/// <summary>
/// Turns the store into the text of <c>docs/06-rendering.md</c>. It lives in
/// <c>Workman.Core</c> because the rendering is domain logic: the eight MCP tools are a thin
/// transport over these methods, and the shapes are unit-tested without a web host.
/// </summary>
/// <param name="clock">"Now" for everything a date is judged against (C242); the system clock when none is given.</param>
public sealed partial class BoardReader(WorkmanQueries queries, BoardQueries board, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>An <c>in_progress</c> item untouched for this long is a parked agent, not a busy one.</summary>
    private const int StaleHours = 4;

    /// <summary>The DATES block's and attention's window: overdue, or due within this many days in the zone.</summary>
    public const int DueSoonDays = 3;

    /// <summary>
    /// doc 06 §4 targets ≤35 lines, paid on every session start. These caps are what keeps it
    /// there on a real run; what they hide is counted in the header and routed to a call.
    /// </summary>
    private const int BriefBindingCap = 5;

    private const int BriefAssumptionCap = 5;
    private const int BriefNoteCap = 3;

    /// <summary>
    /// By slug, null being the oldest workspace: for a caller that holds a slug rather than a request. A
    /// request's workspace is its tenant's id, never a slug looked up here.
    /// </summary>
    public async Task<ScopeResult> ResolveAsync(
        string? workspaceSlug,
        string? scope,
        CancellationToken cancellationToken = default)
        => await board.WorkspaceAsync(workspaceSlug, cancellationToken) is { } workspaceId
            ? await ResolveAsync(workspaceId, scope, cancellationToken)
            : new ScopeResult.Empty();

    public Task<ScopeResult> ResolveAsync(
        Guid workspaceId,
        string? scope,
        CancellationToken cancellationToken = default)
        => ResolveAsync(workspaceId, scope, workspace => board.DefaultScopeAsync(workspace, cancellationToken), cancellationToken);

    /// <summary>
    /// <see cref="ResolveAsync(Guid, string?, CancellationToken)"/> with an ambiguous ref's
    /// candidates ordered around the caller's own default scope — the home <c>work_get</c>'s refusal
    /// orders by — so a resource and the tool never list one ref's candidates differently.
    /// </summary>
    public Task<ScopeResult> ResolveForCallerAsync(
        Guid workspaceId,
        string? scope,
        Guid? sessionId,
        CancellationToken cancellationToken = default)
        => ResolveAsync(
            workspaceId,
            scope,
            async _ => (await ResolveDefaultAsync(workspaceId, null, sessionId, cancellationToken)) is ScopeResult.Found home
                ? home.Item
                : null,
            cancellationToken);

    private async Task<ScopeResult> ResolveAsync(
        Guid workspace,
        string? scope,
        Func<Guid, Task<ScopeRef?>> homeOf,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(scope))
        {
            var fallback = await board.DefaultScopeAsync(workspace, cancellationToken);
            return fallback is null
                ? new ScopeResult.Empty()
                : new ScopeResult.Found(workspace, fallback);
        }

        var asked = scope.Trim();
        var matches = await board.ResolveAsync(workspace, asked, cancellationToken);

        if (matches.Count == 1)
        {
            return new ScopeResult.Found(workspace, matches[0]);
        }

        if (matches.Count == 0)
        {
            return new ScopeResult.Missing(asked, await NearbyAsync(workspace, asked, cancellationToken));
        }

        var home = await homeOf(workspace);
        return new ScopeResult.Ambiguous(
            asked,
            await board.UniqueRefsAsync(workspace, Prefer(matches, home), cancellationToken),
            matches.Count);
    }

    /// <summary>
    /// <c>work_brief</c> with no scope, for a caller whose repository is known — from its
    /// <c>repo:</c> argument, else from the minted session it was launched as. It opens the
    /// project itself, whose brief names the run to resume. Null when neither names a repository,
    /// which leaves the caller on <see cref="ResolveAsync"/>'s busiest run.
    /// </summary>
    public async Task<ScopeResult?> ResolveRepoAsync(
        Guid workspace,
        IReadOnlyList<RepoKey> asked,
        Guid? sessionId,
        CancellationToken cancellationToken = default)
    {
        var keys = asked.Count > 0 || sessionId is not { } session
            ? asked
            : (await board.SessionRepoAsync(session, cancellationToken))?.Keys() ?? [];

        if (keys.Count == 0)
        {
            return null;
        }

        var project = await board.ProjectByRepoAsync(workspace, keys, cancellationToken);
        return project is null
            ? new ScopeResult.Unbound(keys, await board.ProjectRefsAsync(workspace, cancellationToken))
            : new ScopeResult.Found(workspace, project);
    }

    /// <summary>
    /// <c>work_brief</c> with no scope and no repository known. With one live project, or none, that
    /// is <see cref="ResolveAsync"/>'s busiest run as it always was; with several it is
    /// <see cref="ScopeResult.Unchosen"/>, because the busiest run of the whole workspace is as likely
    /// another project's as the caller's. Archived, cancelled and superseded projects do not count.
    /// </summary>
    public async Task<ScopeResult> ResolveUnscopedBriefAsync(
        Guid workspace,
        CancellationToken cancellationToken = default)
    {
        var live = (await board.ProjectsAsync(workspace, cancellationToken))
            .Where(p => p.ArchivedAt is null
                        && p.Status is not (ItemStatus.Cancelled or ItemStatus.Superseded))
            .ToList();

        if (live.Count > 1)
        {
            var choices = new List<ProjectChoice>(live.Count);
            foreach (var project in live)
            {
                var printed = choices.Count < BriefRenderer.UnboundProjectCap
                    ? await board.PrintableRefAsync(workspace, project.Id, project.Ref, cancellationToken)
                    : project.Ref;
                choices.Add(new ProjectChoice(printed, project.Title, project.OpenRuns, project.LastActivityAt));
            }

            return new ScopeResult.Unchosen(choices);
        }

        return await ResolveAsync(workspace, null, cancellationToken);
    }

    /// <summary>
    /// The scope a call lands on when it names none. A caller whose project is known — a minted
    /// session with repo keys — lands on that project's busiest run, never on another project's;
    /// any other caller keeps <see cref="ResolveAsync"/>'s busiest run of the workspace.
    /// </summary>
    public async Task<ScopeResult> ResolveDefaultAsync(
        Guid workspaceId,
        string? scope,
        Guid? sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(scope)
            && sessionId is { } session
            && await ResolveRepoAsync(workspaceId, [], session, cancellationToken) is ScopeResult.Found project)
        {
            var busiest = await board.DefaultScopeAsync(project.WorkspaceId, project.Item.Id, cancellationToken);
            return new ScopeResult.Found(project.WorkspaceId, busiest ?? project.Item);
        }

        return await ResolveAsync(workspaceId, scope, cancellationToken);
    }

    /// <summary>
    /// The scope whose attention block rides on a read of <paramref name="reference"/>: the run that
    /// item sits in, or the item itself above any run. A ref that does not resolve to one item keeps
    /// <paramref name="fallback"/>.
    /// </summary>
    public async Task<ScopeResult.Found> AttentionScopeAsync(
        ScopeResult.Found fallback,
        string? reference,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reference)
            || await board.ResolveAsync(fallback.WorkspaceId, reference.Trim(), cancellationToken) is not [var item])
        {
            return fallback;
        }

        return new ScopeResult.Found(fallback.WorkspaceId, await board.RunOfAsync(item.Id, cancellationToken) ?? item);
    }

    /// <summary>
    /// A bare ref that exists in several runs is disambiguated in favour of the caller's own run.
    /// ACCEPTANCE A-1: the refusal named <c>document-store/3.1</c> to an agent working in
    /// <c>entity-store</c> — a callable line that satisfies doc 04 §3 and sends the caller to the
    /// wrong item, which is worse than naming no candidate at all. LINQ ordering is stable, so
    /// everything else keeps the query's plan order.
    /// </summary>
    internal static IReadOnlyList<ScopeRef> Prefer(IReadOnlyList<ScopeRef> matches, ScopeRef? home)
        => home is null ? matches : [.. matches.OrderByDescending(m => AtHome(m, home))];

    private static bool AtHome(ScopeRef candidate, ScopeRef home)
        => candidate.RefScopeId is { } scope && (scope == home.RefScopeId || scope == home.Id);

    /// <summary>
    /// doc 06 §4. The one call that starts a session: goal, position, the literal next action, the
    /// rules that bind, what is unresolved, and what was addressed to whoever picks this up.
    /// </summary>
    public async Task<string> BriefAsync(
        ScopeResult.Found scope,
        string variant,
        CancellationToken cancellationToken = default)
        => await RefuseVariantAsync(scope, variant, cancellationToken)
           ?? (await RenderBriefAsync(scope, variant, cancellationToken)).Text;

    /// <summary>
    /// The brief and the ids of the notes it rendered — what <see cref="BriefSessionAsync"/> may
    /// consume, and nothing else.
    /// </summary>
    /// <summary>An archived project still opens; its brief's header says so (doc 02).</summary>
    private async Task<string> MarkArchivedAsync(Guid itemId, string text, CancellationToken cancellationToken)
    {
        if (await board.ArchivedAtAsync(itemId, cancellationToken) is not { } archivedAt)
        {
            return text;
        }

        var lines = text.Split('\n');
        lines[0] += $"  ·  archived {archivedAt:yyyy-MM-dd}";
        return string.Join("\n", lines);
    }

    private async Task<(string Text, IReadOnlyList<Guid> RenderedNoteIds)> RenderBriefAsync(
        ScopeResult.Found scope,
        string variant,
        CancellationToken cancellationToken)
    {
        var item = scope.Item;
        if (IsGateVariant(variant))
        {
            return (await RenderGateBriefAsync(scope, cancellationToken), []);
        }

        if (item.Kind == "project")
        {
            var (projectText, renderedIds) = await RenderProjectBriefAsync(scope, variant, cancellationToken);
            return (await MarkArchivedAsync(item.Id, projectText, cancellationToken), renderedIds);
        }

        var header = await board.HeaderAsync(item.Id, cancellationToken);
        var subtree = await queries.SubtreeAsync(item.Id, cancellationToken);
        var frontier = await queries.ReadyFrontierAsync(item.Id, _clock.GetUtcNow(), cancellationToken);
        var constraints = await board.ConstraintsAsync(scope.WorkspaceId, item.Id, cancellationToken);
        var assumptions = await board.AssumptionsAsync(scope.WorkspaceId, item.Id, true, cancellationToken);
        var notes = await board.UnconsumedNotesAsync(scope.WorkspaceId, item.Id, cancellationToken);
        var verify = await board.LastVerificationAsync(item.Id, cancellationToken);
        var attention = await AttentionAsync(scope, cancellationToken);
        var shown = ShownNotes(notes, item.Id, IsWorkerVariant(variant));
        var callable = IsWorkerVariant(variant) ? await CallableAsync(item, cancellationToken) : item.Ref;

        var model = new BriefModel(
            ScopeKind: item.Kind,
            ScopeRef: item.Ref,
            RunRef: header?.RunRef ?? item.Ref,
            ProjectRef: header?.ProjectRef,
            Branch: header?.Branch,
            Head: Short(header?.Head),
            Goal: header?.Goal ?? item.Intent,
            Where: Where(item, subtree),
            Next: IsWorkerVariant(variant)
                ? WorkerNext(callable)
                : Next(
                    item,
                    frontier,
                    subtree,
                    await board.OpenDerivedAsync(item.Id, cancellationToken),
                    await board.UnattendedAsync(item.Id, cancellationToken)),
            Binding: [.. constraints.Take(IsWorkerVariant(variant) ? constraints.Count : BriefBindingCap).Select(ToBinding)],
            BindingTotal: constraints.Count,
            Assumptions: [.. assumptions.Take(BriefAssumptionCap).Select(ToAssumption)],
            AssumptionTotal: assumptions.Count,
            Notes: [.. shown.Select(n => Glyph.Flat(n.Body))],
            NoteTotal: notes.Count,
            AddressedTotal: notes.Count(n => n.ToRef is { Length: > 0 }),
            AddressedTo: notes.FirstOrDefault(n => n.ToRef is { Length: > 0 })?.ToRef,
            LastVerify: verify is null
                ? null
                : new VerifyLine(
                    verify.Command,
                    verify.ResultLine,
                    verify.RunBy.ToString().ToLowerInvariant(),
                    Since(verify.At),
                    verify.Passed,
                    verify.ConfirmedBy,
                    verify.Quote,
                    verify.Basis == EvidenceBasis.Substitute ? Deviated.Substitute(verify.Command, verify.Reason) : null),
            Attention: attention,
            NotesConsumed: IsWorkerVariant(variant) && shown.Any(n => n.ToItemId == item.Id),
            Dates: await DatesAsync(scope, callable, cancellationToken));

        var text = await MarkArchivedAsync(item.Id, BriefRenderer.Render(model, IsWorkerVariant(variant)), cancellationToken);

        if (IsWorkerVariant(variant))
        {
            text += "\n\n" + await WorkerSectionAsync(item, callable, cancellationToken);
        }

        return (text, [.. shown.Select(n => n.Id)]);
    }

    /// <summary>
    /// The resume brief caps notes at <see cref="BriefNoteCap"/>. The worker brief renders every note
    /// addressed to its own item, because rendering is what consumes them: a note past the cap would
    /// never be shown, and a pasted brief has no pointer a worker can follow. Notes the item merely
    /// carries keep the cap — they are not consumed, so the pointer to the rest stays true.
    /// </summary>
    private static IReadOnlyList<NoteRow> ShownNotes(IReadOnlyList<NoteRow> notes, Guid itemId, bool worker)
    {
        if (!worker)
        {
            return [.. notes.Take(BriefNoteCap)];
        }

        var carried = 0;
        return [.. notes.Where(n => n.ToItemId == itemId || carried++ < BriefNoteCap)];
    }

    /// <summary>
    /// A brief with the housekeeping a session owes around it: the sweep of doc 07 §5 before, and
    /// the note consumption of doc 01 §3.4 after a worker variant.
    /// <para>
    /// <b>Every surface that serves a brief calls this and nothing else.</b> Both writes mutate the
    /// attention block the brief ends with, so a second surface that rendered the brief without
    /// them — or with its own copy of them — would return different bytes for the same scope
    /// depending only on which surface was called first. The App API and <c>work_brief</c> are one
    /// query layer with two presentations (doc 13), and this method is where that is true.
    /// </para>
    /// </summary>
    public async Task<string> BriefSessionAsync(
        ScopeResult.Found scope,
        string variant,
        Housekeeping housekeeping,
        CancellationToken cancellationToken = default,
        bool signed = false,
        bool keyed = false,
        string? webBase = null)
    {
        if (await RefuseVariantAsync(scope, variant, cancellationToken) is { } refused)
        {
            return refused;
        }

        await housekeeping.SweepAsync(scope.WorkspaceId, cancellationToken);

        var (brief, rendered) = await RenderBriefAsync(scope, variant, cancellationToken);
        brief = WithServer(brief);

        if (IsWorkerVariant(variant))
        {
            await housekeeping.ConsumeNotesAsync(scope.Item.Id, rendered, cancellationToken);
        }

        if (webBase is not null)
        {
            brief = await WithWebAsync(brief, scope.Item, webBase, cancellationToken);
        }

        return signed ? brief : Unsigned(brief, keyed);
    }

    /// <summary>
    /// Under the header, where the session line also lands. Only a caller that came in over HTTP has a
    /// base to name, so a brief rendered without one prints no line rather than a guessed host.
    /// </summary>
    private async Task<string> WithWebAsync(string brief, ScopeRef item, string webBase, CancellationToken cancellationToken)
    {
        if (await board.LinkRefAsync(item.WorkspaceId, item.Id, cancellationToken) is not { Length: > 0 } fullRef)
        {
            return brief;
        }

        var lines = brief.Split('\n').ToList();
        lines.Insert(Math.Min(1, lines.Count), $"web      {WebLinks.Link(webBase, fullRef)}");
        return string.Join("\n", lines);
    }

    public const string ServerLine = $"server   {ServerVersion.Text}";

    /// <summary>
    /// mcp-fit/2 — which release answered, under the header. Inserted first, so the web and session
    /// lines inserted after it sit above it and it closes the header block.
    /// </summary>
    private static string WithServer(string brief)
    {
        var lines = brief.Split('\n').ToList();
        lines.Insert(Math.Min(1, lines.Count), ServerLine);
        return string.Join("\n", lines);
    }

    public const string UnnamedKeyed ="session  unnamed — work_session(name:\"<the name ListAgents shows for you>\")";

    public const string UnnamedBare =
        "session  unnamed — /workman:setup installs the session helper; then start a new session";

    /// <summary>
    /// doc 11 — a caller with no session writes as its role alone, and two of them on one token
    /// cannot be told apart. Said under the header, where every session looks first, and only here:
    /// a write tool answers an unnamed caller without comment. A caller whose helper sends a client
    /// key can name itself in one call; one without it needs the setup first.
    /// </summary>
    private static string Unsigned(string brief, bool keyed)
    {
        var lines = brief.Split('\n').ToList();
        lines.Insert(Math.Min(1, lines.Count), keyed ? UnnamedKeyed : UnnamedBare);
        return string.Join("\n", lines);
    }

    public static bool IsWorkerVariant(string? variant)
        => variant is not null && variant.Equals("worker", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// doc 06 §5, ranked by cost of ignoring. Six sources, five lines: what gets dropped is decided
    /// by <see cref="AttentionRank"/> rather than by which query happened to run last.
    /// </summary>
    public async Task<IReadOnlyList<AttentionLine>> AttentionAsync(
        ScopeResult.Found scope,
        CancellationToken cancellationToken = default)
    {
        var item = scope.Item;
        var lines = new ScopedAttention(await CallableAsync(item, cancellationToken));
        var homeRef = await HomeRefAsync(item, cancellationToken);
        string Shown(string reference, string? qualified) => ShownRef(reference, qualified, homeRef);

        var lapsed = await board.ExpiredClaimsAsync(item.Id, cancellationToken);
        foreach (var run in lapsed.GroupBy(c => c.RunId))
        {
            lines.Add(LapsedLine([.. run], Shown));
        }

        var folded = lapsed.Select(c => c.ItemId).ToHashSet();

        foreach (var blocker in await board.BlockerFindingsAsync(item.Id, cancellationToken))
        {
            var target = blocker.TargetRef is { Length: > 0 } targetRef
                ? $" against {Shown(targetRef, blocker.TargetQualifiedRef)}"
                : string.Empty;
            var shown = Shown(blocker.FindingRef, blocker.QualifiedRef);
            lines.Add(new AttentionLine(
                AttentionRank.BlockerFinding,
                $"{shown} (BLOCKER) is open{target}: {Glyph.Row(blocker.FindingTitle, 40)}",
                $"work_status(ref:\"{shown}\", to:\"done\")",
                blocker.FindingRef,
                blocker.QualifiedRef));
        }

        // doc 07 §2: nothing promoted this phase and nothing will. The obligation is named, with the
        // call that discharges it, and the agent decides — FINDINGS-live F-L1b.
        foreach (var gate in await board.UngatedPhasesAsync(item.Id, cancellationToken))
        {
            var shown = Shown(gate.PhaseRef, gate.QualifiedRef);
            lines.Add(new AttentionLine(
                AttentionRank.PhaseGateNotRun,
                $"{shown}: all {gate.TaskCount} tasks done, gate not run",
                $"work_brief(scope:\"{shown}\", for:\"gate\") to run it",
                gate.PhaseRef,
                gate.QualifiedRef));
        }

        foreach (var unverified in await board.DoneUnverifiedAsync(item.Id, cancellationToken))
        {
            var shown = Shown(unverified.Ref, unverified.QualifiedRef);
            lines.Add(new AttentionLine(
                AttentionRank.DoneUnverified,
                $"{shown} is done with no orchestrator verification",
                $"work_verify(ref:\"{shown}\", result_line:\"…\", run_by:\"orchestrator\")",
                unverified.Ref,
                unverified.QualifiedRef));
        }

        var now = _clock.GetUtcNow();
        var home = await board.RunOfAsync(item.Id, cancellationToken);
        foreach (var dated in await board.DueSoonAsync(item.Id, home?.Id ?? item.Id, now, DueSoonDays, cancellationToken))
        {
            if (dated.Overdue)
            {
                lines.Add(new AttentionLine(
                    AttentionRank.Overdue,
                    $"overdue: {dated.Ref} {Glyph.Flat(dated.Title)} (due {dated.Due})",
                    $"work_get(refs:[\"{dated.Ref}\"]), then finish it or work_update(ref:\"{dated.Ref}\", due:\"…\")",
                    dated.Ref,
                    dated.QualifiedRef));
            }
            else if (dated.BlockerRefs.Length > 0)
            {
                string[] blockers = [.. dated.BlockerRefs.Zip(dated.BlockerQualifiedRefs, Shown)];
                lines.Add(new AttentionLine(
                    AttentionRank.DueSoonBlocked,
                    $"{dated.Ref} {DueIn(dated.DaysLeft)}, still blocked by {string.Join(", ", blockers)}",
                    $"work_get(refs:[\"{blockers[0]}\"]) to unblock it",
                    dated.Ref,
                    dated.QualifiedRef));
            }
        }

        var assumptions = await board.AssumptionsAsync(scope.WorkspaceId, item.Id, true, cancellationToken);
        foreach (var assumption in assumptions.Where(a => Due(a, now)))
        {
            lines.Add(new AttentionLine(
                AttentionRank.AssumptionPastRevisit,
                RevisitClosed(assumption)
                    ? $"{assumption.Ref} is past revisit_when ({assumption.RevisitRef} is closed)"
                    : $"{assumption.Ref} is past revisit_at ({assumption.RevisitAt!.Value.UtcDateTime:yyyy-MM-dd HH:mm} UTC)",
                $"work_assume(ref:\"{assumption.Callable}\", resolve:\"confirmed\", evidence:\"…\")",
                assumption.Ref,
                assumption.QualifiedRef));
        }

        foreach (var answered in await board.AnsweredQuestionsAsync(item.Id, cancellationToken))
        {
            var shown = Shown(answered.Ref, answered.QualifiedRef);
            lines.Add(AnsweredLine(shown, width => Glyph.Row(answered.Decision, width), answered.Ref, answered.QualifiedRef));
        }

        // ws/13: one line per addressee. Grouped on the bare ref, two runs' 4.1 merged into a line
        // whose work_brief(scope:"4.1") is refused as ambiguous — and each brief consumes only its
        // own notes anyway. A shared bare ref is printed qualified, as every other call is (ws/10).
        var notes = await board.UnconsumedNotesAsync(
            scope.WorkspaceId, item.Id, cancellationToken, openAddresseesOnly: true);
        var addressees = notes.Where(n => n.ToItemId is not null && n.AcknowledgedAt is null)
            .GroupBy(n => n.ToItemId!.Value)
            .ToList();
        var shared = (await board.FactsAsync([.. addressees.Select(a => a.Key)], cancellationToken))
            .Where(f => f.RefShared)
            .Select(f => f.Id)
            .ToHashSet();

        foreach (var addressed in addressees)
        {
            var first = addressed.First();
            var named = shared.Contains(addressed.Key)
                ? await AddresseeRefAsync(scope.WorkspaceId, first, cancellationToken)
                : Shown(first.ToRef!, first.ToQualifiedRef);

            lines.Add(new AttentionLine(
                AttentionRank.UnconsumedNote,
                $"{addressed.Count()} note(s) addressed to {named} unconsumed",
                $"work_brief(scope:\"{named}\", for:\"worker\")",
                first.ToRef,
                first.ToQualifiedRef,
                $"work_note(acknowledge:\"{named}\")"));
        }

        // doc 16 §2: an unattended item is already counted in its run's lease line; one fact, one line.
        foreach (var stale in (await board.StaleInProgressAsync(item.Id, StaleHours, cancellationToken))
                     .Where(s => !folded.Contains(s.Id)))
        {
            var shown = Shown(stale.Ref, stale.QualifiedRef);
            lines.Add(new AttentionLine(
                AttentionRank.StaleInProgress,
                $"{shown} has been in_progress {Glyph.Age(Since(stale.StartedAt))} with no live claim",
                $"work_status(ref:\"{shown}\", to:\"in_progress\") to retake it",
                stale.Ref,
                stale.QualifiedRef));
        }

        return lines;
    }

    /// <summary>
    /// doc 16 §2 — every lapsed lease of one run is one attention line, oldest first (<paramref name="run"/> is
    /// ordered by lapse). One lease reads as it always did, with the call that retakes it on its tree; several read
    /// as a count and the oldest, with <c>work_next</c>, which lists them all, and the retake of the oldest beside it.
    /// </summary>
    private static AttentionLine LapsedLine(IReadOnlyList<ClaimRow> run, Func<string, string?, string> shown)
    {
        var oldest = run[0];
        var (on, tree) = oldest.Tree is { } t
            ? ($" on tree \"{Glyph.Flat(t)}\"", $", tree:\"{t}\"")
            : (string.Empty, string.Empty);
        var item = shown(oldest.ItemRef, oldest.QualifiedRef);
        var retake = $"work_status(ref:\"{item}\", to:\"in_progress\"{tree})";
        var ago = Glyph.Ago(Since(oldest.ExpiresAt));

        if (run.Count == 1)
        {
            return new AttentionLine(
                AttentionRank.ExpiredClaim,
                $"{item} claim by {oldest.AgentName}{on} expired {ago}",
                $"{retake} to retake it",
                oldest.ItemRef,
                oldest.QualifiedRef);
        }

        var scope = oldest.RunRef is { } runRef ? shown(runRef, oldest.RunQualifiedRef) : null;
        return new AttentionLine(
            AttentionRank.ExpiredClaim,
            $"{run.Count} lapsed leases{(scope is null ? string.Empty : $" in {scope}")}, "
            + $"oldest {item} by {oldest.AgentName}{on} {ago}",
            scope is null ? "work_next() lists them" : $"work_next(scope:\"{scope}\") lists them",
            oldest.ItemRef,
            oldest.QualifiedRef,
            $"{retake} to resume or take over the oldest");
    }

    /// <summary>
    /// mcp-fit/7: a question's close carries its answer in <c>reason</c> (<c>WorkWriter.AnswerAsync</c>). The decision is
    /// quoted in at most 40 characters, fewer when the ref would push the line past <see cref="Columns.Width"/>, and
    /// never fewer than 12: a ref is never shortened (doc 06 §1), so only a long one makes the line wider.
    /// </summary>
    internal static AttentionLine AnsweredLine(string shown, Func<int, string> decision, string reference, string qualified)
    {
        var call = $"work_status(ref:\"{shown}\", to:\"done\", reason:\"…\")";
        string What(string quoted) => $"{shown} may be answered: decision \"{quoted}\"";
        var room = Columns.Width - $"{Glyph.Warn} {What(string.Empty)} — {call}".Length;
        return new AttentionLine(
            AttentionRank.QuestionAnswered,
            What(decision(Math.Clamp(room, 12, 40))),
            call,
            reference,
            qualified);
    }

    /// <summary>The ref of the scope <paramref name="item"/> numbers in: itself for a run or project, else its run's.</summary>
    private async Task<string?> HomeRefAsync(ScopeRef item, CancellationToken cancellationToken)
        => item.RefScopeId is not { } home ? null
            : home == item.Id ? item.Ref
            : await board.RefOfAsync(home, cancellationToken);

    /// <summary>
    /// mcp-fit/1. <paramref name="reference"/> as a reader whose ref scope is <paramref name="homeRef"/> must
    /// read it: bare inside that scope (and for a run or project, whose qualified ref is its bare one), else
    /// run-qualified. A project's attention block spans every run under it, and "2 claim … expired" named
    /// none of them. <see cref="BoardQueries.ShownRef"/> is the same rule in SQL.
    /// </summary>
    internal static string ShownRef(string reference, string? qualified, string? homeRef)
        => qualified is { Length: > 0 } q
           && !q.Equals(reference, StringComparison.OrdinalIgnoreCase)
           && !(homeRef is not null && q.Equals($"{homeRef}/{reference}", StringComparison.OrdinalIgnoreCase))
            ? q
            : reference;

    /// <summary>
    /// The ref a worker brief prints for calls and its URI: qualified once another run holds the same
    /// bare ref, since a pasted brief that names an ambiguous ref sends its worker into a refusal.
    /// </summary>
    private async Task<string> CallableAsync(ScopeRef item, CancellationToken cancellationToken)
    {
        var facts = await board.FactsAsync([item.Id], cancellationToken);
        return await CallableAsync(item, facts.FirstOrDefault(), cancellationToken);
    }

    /// <summary>
    /// The scope to print for a note's addressee. A run numbers its own refs, so the note query's
    /// run-qualified ref of a run is its bare ref — ambiguous once anything else holds it. That case
    /// falls back to the form <see cref="BoardQueries.UniqueRefAsync"/> checked to resolve alone.
    /// </summary>
    private async Task<string> AddresseeRefAsync(Guid workspaceId, NoteRow note, CancellationToken cancellationToken)
    {
        var named = note.ToQualifiedRef ?? note.ToRef!;
        var matches = await board.ResolveAsync(workspaceId, named, cancellationToken);
        if (matches.Count <= 1 || matches.FirstOrDefault(m => m.Id == note.ToItemId) is not { } addressee)
        {
            return named;
        }

        return await board.UniqueRefAsync(workspaceId, addressee, cancellationToken) ?? named;
    }

    private async Task<string> WorkerSectionAsync(
        ScopeRef item,
        string callable,
        CancellationToken cancellationToken)
    {
        var criteria = await board.CriteriaAsync([item.Id], cancellationToken);
        var facts = (await board.FactsAsync([item.Id], cancellationToken)).FirstOrDefault();
        var lines = new List<string>(BriefRenderer.Wrap($"YOUR TASK  {item.Ref} — ", item.Title, 11));

        if (item.Intent is { Length: > 0 })
        {
            lines.AddRange(BriefRenderer.Wrap("  intent    ", item.Intent, 12));
        }

        if (item.Status == ItemStatus.InProgress && facts?.HeldBy is { Length: > 0 } holder)
        {
            lines.Add($"  held by   {Glyph.Flat(holder)}");
        }

        foreach (var wait in (await WaitingOnAsync(item.WorkspaceId, [item.Id], cancellationToken))[item.Id])
        {
            lines.AddRange(BriefRenderer.Wrap("  ", wait, 13));
        }

        if (item.Kind == "wait")
        {
            return string.Join("\n", [.. lines, .. WaitWorkerLines(callable)]);
        }

        lines.Add(criteria.Count == 0
            ? "  criteria  none recorded — work_update(ref:\"" + callable + "\", criteria:[…]) before starting"
            : "  criteria");
        // A done-criterion is what the work is judged against, so it wraps and never clips.
        foreach (var c in criteria)
        {
            var label = $"    {(c.Checked ? "✓" : "✗")} c{c.Seq} ";
            lines.AddRange(BriefRenderer.Wrap(label, c.Text, label.Length));
        }

        // Never clipped: the done guard compares the command recorded by work_verify to this one
        // character for character, and a mismatch used to be invisible until the refusal.
        if (facts?.VerifyCmd is { Length: > 0 } verifyCmd)
        {
            lines.Add(facts.VerifyManual ? $"  verify    (manual) {verifyCmd}" : $"  verify    {verifyCmd}");
        }

        lines.Add("  report    status / files / verify / red_check / deviations / assumptions / risks / not_done");
        lines.Add($"  brief     {WorkUris.ItemBrief(callable)}");
        lines.Add($"  Next: work_report(ref:\"{callable}\", …) with the fields above; closing is the orchestrator's call.");
        lines.Add($"        work_verify(ref:\"{callable}\", …, run_by:\"worker\") records a claim, not evidence.");

        return string.Join("\n", lines);
    }

    /// <summary>
    /// deadlines/3 — a wait has nothing to build and nothing to verify: it closes when what it waits on arrives, by any
    /// role, and a worker closes it with the report it already has.
    /// </summary>
    private static IEnumerable<string> WaitWorkerLines(string callable)
    {
        yield return "  closes    when it arrives; what arrived is its evidence, recorded as an observation note";
        yield return $"  brief     {WorkUris.ItemBrief(callable)}";
        yield return $"  Next: work_report(ref:\"{callable}\", status:\"done\", verify:\"<what arrived>\") closes it.";
    }

    /// <summary>
    /// An open assumption is due once its revisit item has closed, or once its <c>revisit_at</c> has passed as of
    /// <paramref name="now"/> (the injected clock). Either is enough; both still make one line.
    /// </summary>
    public static bool Due(AssumptionRow assumption, DateTimeOffset now)
        => assumption.State == AssumptionState.Open
           && (RevisitClosed(assumption) || assumption.RevisitAt is { } at && at <= now);

    private static bool RevisitClosed(AssumptionRow assumption)
        => assumption.RevisitStatus is ItemStatus.Done or ItemStatus.Cancelled or ItemStatus.Superseded;

    /// <summary>"due today", "due tomorrow", "due in N days".</summary>
    internal static string DueIn(int daysLeft) => daysLeft switch
    {
        <= 0 => "due today",
        1 => "due tomorrow",
        _ => $"due in {daysLeft} days",
    };

    /// <summary>
    /// The brief's DATES block, or null when nothing in scope is overdue or due within <see cref="DueSoonDays"/>
    /// days — which keeps an undated scope's brief byte-for-byte what it was.
    /// </summary>
    private async Task<DatesBlock?> DatesAsync(ScopeResult.Found scope, string handle, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var home = await board.RunOfAsync(scope.Item.Id, cancellationToken);
        var rows = await board.DueSoonAsync(scope.Item.Id, home?.Id ?? scope.Item.Id, now, DueSoonDays, cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        var zone = await board.ZoneTodayAsync(scope.WorkspaceId, now, cancellationToken);
        var until = zone.Today.AddDays(DueSoonDays).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return new DatesBlock(
            zone.Zone,
            zone.Day,
            [.. rows.Take(BriefRenderer.DatesCap).Select(r => new DateLine(r.Ref, r.Title, r.Due, r.DaysLeft, r.Overdue, r.Blockers))],
            rows.Count,
            $"work_agenda(scope:\"{handle}\", until:\"{until}\")");
    }

    private static BindingLine ToBinding(ConstraintRow row)
        => new(row.Ref, row.Text, row.Kind == ConstraintKind.RedLine, row.Route);

    private static AssumptionLine ToAssumption(AssumptionRow row)
        => new(
            row.Ref,
            row.Statement,
            row.Evidence.ToString().ToLowerInvariant(),
            row.Reversal?.ToString().ToLowerInvariant(),
            row.RevisitRef);

    private static string Where(ScopeRef item, IReadOnlyList<SubtreeNode> subtree)
    {
        var phases = subtree.Where(n => n.Kind == "phase" && n.ParentId == item.Id).ToList();
        var root = subtree.FirstOrDefault(n => n.Id == item.Id);
        var (done, total) = root is null ? (0, 0) : (root.DoneCount, Total(root));

        if (phases.Count == 0)
        {
            return subtree.All(n => n.Id == item.Id)
                ? $"{Glyph.Kind(item.Kind)} {item.Ref} has no children yet."
                : $"{done} of {total} done.";
        }

        var current = phases.FirstOrDefault(p => p.DoingCount > 0 || p.ReviewCount > 0)
                      ?? phases.FirstOrDefault(p => p.OpenCount > 0 || p.BlockedCount > 0)
                      ?? phases[^1];
        var index = phases.IndexOf(current) + 1;

        return $"phase {index} of {phases.Count} — {Glyph.Flat(current.Title)}. "
             + $"{done} of {total} done across the run.";
    }

    /// <summary>The denominator of an "X of Y": a node's counted descendants that are not cancelled or superseded.</summary>
    internal static long Total(SubtreeNode node)
        => node.OpenCount + node.DoingCount + node.BlockedCount + node.ReviewCount + node.DoneCount;

    /// <summary>
    /// The literal next action (doc 06 §4). It names <c>work_get</c> first because that call exists
    /// on every role, and the transition after it, so the line stays a single copyable instruction.
    /// </summary>
    private static string Next(
        ScopeRef item,
        IReadOnlyList<ReadyItem> frontier,
        IReadOnlyList<SubtreeNode> subtree,
        IReadOnlyList<ItemFacts> derived,
        IReadOnlyList<UnattendedRow> unattended)
    {
        if (unattended.Count > 0)
        {
            return ResumeNext(unattended[0]);
        }

        if (frontier.Count > 0)
        {
            var first = frontier[0];
            return $"work_get(refs:[\"{first.Ref}\"])  then  work_status(ref:\"{first.Ref}\", to:\"in_progress\")";
        }

        var doing = subtree.FirstOrDefault(n => n.Status == ItemStatus.InProgress);
        if (doing is not null)
        {
            return $"work_verify(ref:\"{doing.Ref}\", result_line:\"…\", run_by:\"orchestrator\")  "
                 + $"then  work_status(ref:\"{doing.Ref}\", to:\"done\")";
        }

        var blocked = subtree.FirstOrDefault(n => n.Status == ItemStatus.Blocked);
        if (blocked is not null)
        {
            return $"work_threads(scope:\"{item.Ref}\", include:\"deps\") — nothing is ready; "
                 + $"{blocked.Ref} is blocked";
        }

        var open = subtree.Any(n => n.Id != item.Id && n.Status is ItemStatus.Open or ItemStatus.Ready);
        if (open)
        {
            return $"work_next(scope:\"{item.Ref}\")";
        }

        if (item.Status is ItemStatus.Done or ItemStatus.Cancelled or ItemStatus.Superseded)
        {
            var status = item.Status.ToString().ToLowerInvariant();
            return derived is [var first, ..]
                ? $"work_get(refs:[\"{Callable(first.Ref, first)}\"]) — {item.Ref} is {status}; "
                  + $"{Callable(first.Ref, first)} derived from it is still open"
                : $"nothing left — {item.Ref} is {status}";
        }

        return $"work_status(ref:\"{item.Ref}\", to:\"done\") — every child is closed";
    }

    /// <summary>
    /// doc 16 §2 — started work whose lease lapsed comes before fresh work, and says it is a resume or a take-over,
    /// with whom it was and how long ago, so nobody mistakes it for an item never begun.
    /// </summary>
    internal static string ResumeNext(UnattendedRow oldest)
    {
        var shown = oldest.Ref;
        var tree = oldest.Tree is { } t ? $", tree:\"{t}\"" : string.Empty;
        return $"work_status(ref:\"{shown}\", to:\"in_progress\"{tree}) — resume or take over: in progress, "
             + $"last held by {Glyph.Flat(oldest.Holder)}, lease lapsed {Glyph.Ago(Since(oldest.LapsedAt))}";
    }

    /// <summary>
    /// The worker variant's next action. A worker does not own its task's status — the orchestrator
    /// claims, verifies and closes, and a worker token cannot call <c>work_status</c> — so the line
    /// names the hand-back, never a transition.
    /// </summary>
    private static string WorkerNext(string callable)
        => $"do the task, then work_report(ref:\"{callable}\", status:\"done\", files:[…], verify:\"…\", …)";

    private async Task<IReadOnlyList<string>> NearbyAsync(
        Guid workspaceId,
        string asked,
        CancellationToken cancellationToken)
    {
        var hits = await queries.SearchAsync(workspaceId, asked, 3, null, itemsOnly: true, cancellationToken);
        var printed = new List<string>(hits.Count);
        foreach (var hit in hits)
        {
            printed.Add(await board.PrintableRefAsync(workspaceId, hit.Id, hit.Ref, cancellationToken));
        }

        return printed;
    }

    private static TimeSpan Since(DateTimeOffset at)
    {
        var span = DateTimeOffset.UtcNow - at;
        return span < TimeSpan.Zero ? TimeSpan.Zero : span;
    }

    private static string? Short(string? sha)
        => sha is { Length: > 8 } ? sha[..8] : sha;
}
