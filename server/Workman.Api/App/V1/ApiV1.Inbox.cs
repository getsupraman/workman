using Workman.Core.Board;
using Microsoft.AspNetCore.Mvc;
using Workman.Core.Domain;
using Workman.Core.Queries;
using Workman.Core.Rendering;
using Workman.Mcp;

namespace Workman.Api.App.V1;

public static partial class ApiV1
{
    /// <summary>The attention block's stale threshold (<c>BoardReader.StaleHours</c>).</summary>
    private const int StaleHours = 4;

    /// <summary>The longest <c>detail</c>, ellipsis included.</summary>
    private const int DetailLength = 200;

    private static async Task<IResult> InboxAsync(
        [FromQuery] Guid? project,
        BoardQueries board,
        ApiQueries api,
        RequestTenant tenant,
        WebBase web,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var snapshot = await SnapshotAsync(api, tenant, cancellationToken);

        var book = new V1Book(api, board);
        IReadOnlyList<Guid> scopes;

        if (project is { } id)
        {
            if (!await KnownAsync(book, snapshot, id, cancellationToken))
            {
                return NoItem(id);
            }

            scopes = [id];
        }
        else
        {
            scopes = [.. (await board.ProjectsAsync(snapshot.WorkspaceId, cancellationToken)).Select(p => p.Id)];
        }

        var rows = await InboxRowsAsync(snapshot, scopes, book, board, api, web.Current, clock.GetUtcNow(), cancellationToken);
        return Results.Ok(new InboxView(snapshot.AsOf, snapshot.Seq, rows, GroupCounts(rows)));
    }

    private static InboxGroupCountsView GroupCounts(IReadOnlyList<InboxRowView> rows)
    {
        int Count(string group) => rows.Count(r => r.Group == group);
        return new InboxGroupCountsView(
            Count(InboxGroups.Decide), Count(InboxGroups.Waiting), Count(InboxGroups.BlockedUndated), Count(InboxGroups.Housekeeping));
    }

    private sealed record Waiting(
        string Kind,
        Guid ItemId,
        string What,
        DateTimeOffset Since,
        Func<string, string> Call,
        string? Detail = null,
        string? Actor = null,
        string? Tree = null,
        int Count = 1,
        Guid? WaitId = null);

    /// <summary>
    /// Everything waiting on a human under the scopes, newest first. Each source is the query the
    /// attention block uses for the same line (<c>BoardReader.AttentionAsync</c>), so the inbox and
    /// what an agent is told never disagree. One row per kind and item, so the key is stable.
    /// </summary>
    private static async Task<IReadOnlyList<InboxRowView>> InboxRowsAsync(
        Snapshot snapshot,
        IReadOnlyList<Guid> scopes,
        V1Book book,
        BoardQueries board,
        ApiQueries api,
        string? webBase,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var waiting = new List<Waiting>();

        // Each source reads every scope in one command, through the query the attention block runs for one scope. Rows
        // are taken scope by scope, as one call per scope added them, so the first per kind and item still wins.
        IEnumerable<T> Every<T>(ILookup<Guid, T> scoped) => scopes.SelectMany(s => scoped[s]);

        foreach (var row in Every(await api.BlockedOnAPersonAsync(scopes, cancellationToken)))
        {
            waiting.Add(new Waiting(
                "blocked", row.Id, "blocked, and nothing open blocks it — it waits on a decision",
                row.Since, q => $"work_status(ref:\"{q}\", to:\"in_progress\")"));
        }

        foreach (var row in Every(await api.BlockedOnAWaitAsync(scopes, cancellationToken)))
        {
            waiting.Add(new Waiting(
                "blocked", row.Id, "blocked by an open wait — it waits on someone else's answer",
                row.Since, q => $"work_status(ref:\"{q}\", to:\"in_progress\")", WaitId: row.WaitId));
        }

        foreach (var wait in Every(await api.OpenWaitsAsync(scopes, cancellationToken)))
        {
            waiting.Add(new Waiting(
                "wait", wait.Id, "open wait — close it when the answer arrives",
                wait.Since, q => $"work_status(ref:\"{q}\", to:\"done\")"));
        }

        foreach (var blocker in Every(await board.BlockerFindingsAsync(scopes, cancellationToken)))
        {
            waiting.Add(new Waiting(
                "blocker_finding", blocker.FindingId, BlockerWhat(null, blocker.FindingTitle),
                DateTimeOffset.MinValue, q => $"work_status(ref:\"{q}\", to:\"done\")"));
        }

        foreach (var question in Every(await api.OpenQuestionsAsync(scopes, cancellationToken)))
        {
            waiting.Add(new Waiting(
                "question", question.Id, "open question",
                question.Since, q => $"work_status(ref:\"{q}\", to:\"done\")"));
        }

        foreach (var claim in Every(await board.ExpiredClaimsAsync(scopes, cancellationToken)))
        {
            var (on, tree) = claim.Tree is { } t ? ($" on tree \"{t}\"", $", tree:\"{t}\"") : (string.Empty, string.Empty);
            waiting.Add(new Waiting(
                "expired_claim", claim.ItemId, $"claim by {claim.AgentName}{on} expired",
                claim.ExpiresAt, q => $"work_status(ref:\"{q}\", to:\"in_progress\"{tree})",
                Actor: claim.AgentName, Tree: claim.Tree));
        }

        // Due when the revisit item closed or revisit_at passed (BoardReader.Due): one row per scope item, and an
        // assumption that meets both is still counted once.
        var assumptions = await board.AssumptionsAsync(snapshot.WorkspaceId, scopes, true, cancellationToken);
        foreach (var scope in scopes)
        {
            var due = assumptions[scope]
                .Where(a => a.ScopeItemId is not null && BoardReader.Due(a, now))
                .GroupBy(a => a.ScopeItemId!.Value);

            foreach (var group in due)
            {
                var first = group.First();
                var count = group.Count();
                waiting.Add(new Waiting(
                    "assumption_due", group.Key,
                    $"{count} assumption(s) past revisit_when: {string.Join(", ", group.Select(a => a.Ref))}",
                    group.Max(DueSince) ?? DateTimeOffset.MinValue,
                    _ => $"work_assume(ref:\"{first.Callable}\", resolve:\"confirmed\", evidence:\"…\")",
                    Detail: OneLine(first.Statement, count > 1 ? $" (+{count - 1} more)" : string.Empty),
                    Count: count));
            }
        }

        // deadlines: an open item past its due waits on whoever set the date — a person decides to finish it or
        // move it. The window is 0: only what is overdue now, not what is merely due soon.
        foreach (var overdue in Every(await board.DueSoonAsync(scopes, null, now, 0, cancellationToken)).Where(d => d.Overdue))
        {
            waiting.Add(new Waiting(
                "overdue", overdue.Id, $"overdue: was due {overdue.Due}",
                overdue.DueEnd, q => $"work_update(ref:\"{q}\", due:\"…\") or finish it",
                Detail: OneLine($"due {overdue.Due}")));
        }

        foreach (var unverified in Every(await board.DoneUnverifiedAsync(scopes, cancellationToken)))
        {
            waiting.Add(new Waiting(
                "done_unverified", unverified.Id, "done with no orchestrator verification",
                unverified.ClosedAt ?? DateTimeOffset.MinValue,
                q => $"work_verify(ref:\"{q}\", result_line:\"…\", run_by:\"orchestrator\")"));
        }

        foreach (var stale in Every(await board.StaleInProgressAsync(scopes, StaleHours, cancellationToken)))
        {
            waiting.Add(new Waiting(
                "stale_in_progress", stale.Id, "in_progress with no live claim",
                stale.StartedAt, q => $"work_status(ref:\"{q}\", to:\"in_progress\")"));
        }

        var notes = await board.UnconsumedNotesAsync(
            snapshot.WorkspaceId, scopes, cancellationToken, openAddresseesOnly: true);

        foreach (var scope in scopes)
        {
            foreach (var addressed in notes[scope].Where(n => n.ToItemId is not null && n.AcknowledgedAt is null).GroupBy(n => n.ToItemId!.Value))
            {
                waiting.Add(new Waiting(
                    "unconsumed_note", addressed.Key, $"{addressed.Count()} note(s) addressed to it unconsumed",
                    addressed.Min(n => n.CreatedAt), q => $"work_brief(scope:\"{q}\", for:\"worker\")",
                    Detail: OneLine(addressed.OrderBy(n => n.CreatedAt).ThenBy(n => n.Id).First().Body),
                    Count: addressed.Count()));
            }
        }

        var waits = waiting.Where(w => w.WaitId is not null).Select(w => w.WaitId!.Value).ToList();
        await book.PlacedAsync(waiting.Select(w => w.ItemId).Concat(waits), cancellationToken);

        // mcp-fit/7: the due a group reads and the not_before that hides a row until it starts.
        var dates = (await board.DatesAsync(
                [.. waiting.Where(w => w.Kind is not "done_unverified").Select(w => w.ItemId).Concat(waits).Distinct()],
                cancellationToken))
            .ToDictionary(d => d.ItemId);

        // The facts the agents' lines do not carry: one query per source, for every row at once.
        var reasons = (await api.BlockedReasonsAsync(
                [.. waiting.Where(w => w.Kind == "blocked").Select(w => w.ItemId).Distinct()], cancellationToken))
            .ToDictionary(r => r.ItemId, r => r.Reason);
        var facts = (await api.InboxFactsAsync(
                [.. waiting.Where(w => w.Kind is "blocker_finding" or "done_unverified").Select(w => w.ItemId).Distinct()],
                cancellationToken))
            .ToDictionary(f => f.Id);
        await book.ItemsAsync(facts.Values.Select(f => f.ParentId), cancellationToken);

        return [.. waiting
            .DistinctBy(w => (w.Kind, w.ItemId))
            .Select(w => (Row: w, Group: GroupOf(w, dates)))
            .Where(g => g.Group == InboxGroups.Housekeeping
                        || dates.GetValueOrDefault(g.Row.ItemId)?.NotBeforeStart is not { } start
                        || start <= now)
            .Select(g =>
            {
                var (w, group) = g;
                var dated = group == InboxGroups.Housekeeping
                    ? null
                    : dates.GetValueOrDefault(w.WaitId ?? w.ItemId);
                var item = book.Item(w.ItemId);
                var since = w.Since == DateTimeOffset.MinValue ? book.Row(w.ItemId).OpenedAt : w.Since;
                var fact = facts.GetValueOrDefault(w.ItemId);
                var target = w.Kind == "blocker_finding" ? book.Item(fact?.ParentId) : null;
                var chase = w.Kind == "blocked" ? dates.GetValueOrDefault(w.ItemId) : null;
                var what = chase?.FollowUp is { } followUp
                    ? $"blocked, waiting — chase {followUp}" + (chase.FollowUpEnd <= now ? ", overdue" : string.Empty)
                    : target is not null
                        ? BlockerWhat(target.QualifiedRef, item.Title)
                        : w.What;

                var detail = w.Kind switch
                {
                    "question" or "wait" => OneLine(book.Row(w.ItemId).Intent),
                    "blocked" => OneLine(reasons.GetValueOrDefault(w.ItemId)),
                    "blocker_finding" => OneLine(Against(fact?.Source, target?.Title)),
                    _ => w.Detail,
                };

                return new InboxRowView(
                    $"{w.Kind}:{w.ItemId}",
                    w.Kind,
                    item,
                    book.RunOf(w.ItemId),
                    what,
                    since,
                    w.WaitId is { } waitId
                        ? $"work_status(ref:\"{book.Item(waitId).QualifiedRef}\", to:\"done\") when its answer arrives"
                        : w.Call(item.QualifiedRef),
                    w.Kind is "question" or "blocked" or "overdue" or "wait" ? "human" : "controller",
                    detail,
                    w.Kind == "done_unverified" ? fact?.ClosedBy : w.Actor,
                    w.Tree,
                    target,
                    w.Count,
                    webBase is not null && item.FullRef is { Length: > 0 } ? WebLinks.Link(webBase, book.LinkRef(w.ItemId)) : null,
                    group,
                    dated?.Due,
                    dated?.Due is null ? null : dated.DueEnd,
                    chase?.FollowUp,
                    chase?.FollowUp is null ? null : chase.FollowUpEnd);
            })
            .OrderByDescending(r => r.Since)
            .ThenBy(r => r.Key, StringComparer.Ordinal)];
    }

    /// <summary>
    /// mcp-fit/7 (doc 10 inbox <c>group</c>): a wait, a blocked item with a chase date (doc 16 §7) and a blocked item a
    /// wait holds, wait; a blocked item nothing
    /// open holds needs a decision by its due, or has no date; questions and overdue items are decisions; every
    /// controller kind is housekeeping.
    /// </summary>
    private static string GroupOf(Waiting row, IReadOnlyDictionary<Guid, ItemDatesRow> dates) => row.Kind switch
    {
        "wait" => InboxGroups.Waiting,
        "blocked" when dates.GetValueOrDefault(row.ItemId)?.FollowUp is not null => InboxGroups.Waiting,
        "blocked" when row.WaitId is not null => InboxGroups.Waiting,
        "blocked" => dates.GetValueOrDefault(row.ItemId)?.Due is null ? InboxGroups.BlockedUndated : InboxGroups.Decide,
        "question" or "overdue" => InboxGroups.Decide,
        _ => InboxGroups.Housekeeping,
    };

    /// <summary>When an assumption fell due: the revisit item's close, or its revisit_at — the later one that happened.</summary>
    private static DateTimeOffset? DueSince(AssumptionRow assumption)
        => new[] { assumption.RevisitClosedAt, assumption.RevisitAt }.Max();

    /// <summary>A blocker finding's line; its target by the book's ref (doc 10 rule 2), which resolves to it alone.</summary>
    private static string BlockerWhat(string? targetRef, string findingTitle)
        => targetRef is { Length: > 0 }
            ? $"BLOCKER finding open against {targetRef}: {findingTitle}"
            : $"BLOCKER finding open: {findingTitle}";

    private static string? Against(string? source, string? targetTitle)
        => (source is { Length: > 0 }, targetTitle is { Length: > 0 }) switch
        {
            (true, true) => $"{source} · against: {targetTitle}",
            (true, false) => source,
            (false, true) => $"against: {targetTitle}",
            _ => null,
        };

    /// <summary>The first non-empty line of <paramref name="text"/>, shortened so that with <paramref name="suffix"/> it fits <see cref="DetailLength"/>.</summary>
    private static string? OneLine(string? text, string suffix = "")
    {
        var line = text?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return line is null ? null : Glyph.Row(line, Math.Max(2, DetailLength - suffix.Length)) + suffix;
    }
}
