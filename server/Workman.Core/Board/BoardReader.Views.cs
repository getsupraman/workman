using Workman.Core.Domain;
using Workman.Core.Queries;
using Workman.Core.Rendering;
using Workman.Core.Writing;

namespace Workman.Core.Board;

public sealed partial class BoardReader
{
    private static readonly string[] AllThreads =
        ["assumptions", "findings", "followups", "notes", "stale", "deps"];

    /// <summary>doc 01 §3.1 — the ready frontier, with the verification each row will be judged by.</summary>
    public async Task<string> NextAsync(
        ScopeResult.Found scope,
        int limit,
        string? kind,
        CancellationToken cancellationToken = default)
    {
        var frontier = await queries.ReadyFrontierAsync(scope.Item.Id, _clock.GetUtcNow(), cancellationToken);
        var filtered = kind is { Length: > 0 }
            ? frontier.Where(f => f.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase)).ToList()
            : [.. frontier];
        var unattended = (await board.UnattendedAsync(scope.Item.Id, cancellationToken))
            .Where(u => kind is not { Length: > 0 } || u.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var resume = await ResumeLinesAsync(scope, unattended, limit, cancellationToken);
        resume = [.. resume, .. await ChaseLinesAsync(scope, kind, limit, cancellationToken)];

        if (filtered.Count == 0)
        {
            return string.Join("\n", resume.Append(
                $"NEXT  nothing is ready under {scope.Item.Ref}.\n"
                + $"      work_threads(scope:\"{scope.Item.Ref}\", include:\"deps\") shows what is waiting, "
                + $"work_tree(scope:\"{scope.Item.Ref}\") the shape."));
        }

        var shown = filtered.Take(limit).ToList();
        var facts = await FactsAsync(shown.Select(f => f.Id), cancellationToken);

        var lines = new List<string>(resume)
        {
            $"NEXT  {shown.Count} of {filtered.Count} ready under {scope.Item.Ref}",
            string.Empty,
        };

        foreach (var row in shown)
        {
            facts.TryGetValue(row.Id, out var fact);
            lines.Add(BoardRenderer.Row(new BoardItem(
                row.Ref,
                row.Kind,
                ItemStatus.Ready,
                row.Title,
                Evidence: EvidenceOf(fact),
                Flags: fact?.ReviewRequired == true ? [Flag.ReviewRequired] : null)));

            if (row.VerifyCmd is { Length: > 0 })
            {
                lines.AddRange(BriefRenderer.Wrap(
                    "      verify  ", fact is { VerifyManual: true } ? $"(manual) {row.VerifyCmd}" : row.VerifyCmd, 14));
            }
            else
            {
                lines.Add($"      verify  none recorded — work_update(ref:\"{row.Ref}\", verify_cmd:\"…\") before closing");
            }
        }

        lines.Add(string.Empty);
        lines.Add($"Next: work_get(refs:[\"{shown[0].Ref}\"]) for the full brief, "
                + $"then work_status(ref:\"{shown[0].Ref}\", to:\"in_progress\").");

        return string.Join("\n", lines);
    }

    /// <summary>
    /// doc 16 §7 — the blocked items with a chase date, in a block of their own above the frontier: an overdue chase
    /// first, then by date, each with what it waits on. Empty when none has one, so work_next reads as before.
    /// </summary>
    private async Task<IReadOnlyList<string>> ChaseLinesAsync(
        ScopeResult.Found scope,
        string? kind,
        int limit,
        CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var home = await board.RunOfAsync(scope.Item.Id, cancellationToken);
        var chases = (await board.ChasesAsync(scope.Item.Id, home?.Id ?? scope.Item.Id, now, cancellationToken))
            .Where(c => kind is not { Length: > 0 } || c.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (chases.Count == 0)
        {
            return [];
        }

        var shown = chases.Take(limit).ToList();
        var overdue = chases.Count(c => c.Overdue);
        var lines = new List<string>
        {
            $"WAITING  {shown.Count} of {chases.Count} blocked with a chase date under {scope.Item.Ref}"
            + (overdue > 0 ? $", {overdue} overdue" : string.Empty),
            string.Empty,
        };

        foreach (var row in shown)
        {
            lines.Add(BoardRenderer.Row(new BoardItem(row.Ref, row.Kind, ItemStatus.Blocked, row.Title)));
            lines.AddRange(BriefRenderer.Wrap(
                "      chase   ",
                $"{row.FollowUp}{(row.Overdue ? ", overdue" : string.Empty)}"
                + (row.Reason is { Length: > 0 } reason ? $" — waits on: {Glyph.Flat(reason)}" : string.Empty),
                14));
        }

        if (shown.Count < chases.Count)
        {
            lines.AddRange(BriefRenderer.Wrap(
                "      more    ", $"work_agenda(scope:\"{scope.Item.Ref}\", until:\"<a day>\") lists every chase", 14));
        }

        lines.Add(string.Empty);
        return lines;
    }

    /// <summary>
    /// doc 16 §2 — the unattended items above the frontier, in a block of their own: each was started and its lease
    /// lapsed, so it is resumed or taken over, never handed out as fresh work. Empty when there are none.
    /// </summary>
    private async Task<IReadOnlyList<string>> ResumeLinesAsync(
        ScopeResult.Found scope,
        IReadOnlyList<UnattendedRow> unattended,
        int limit,
        CancellationToken cancellationToken)
    {
        if (unattended.Count == 0)
        {
            return [];
        }

        var shown = unattended.Take(limit).ToList();
        var facts = await FactsAsync(shown.Select(u => u.Id), cancellationToken);
        var lines = new List<string>
        {
            $"RESUME OR TAKE OVER  {shown.Count} of {unattended.Count} in progress under {scope.Item.Ref}, no live lease",
            string.Empty,
        };

        foreach (var row in shown)
        {
            facts.TryGetValue(row.Id, out var fact);
            var callable = Callable(row.Ref, fact);
            var tree = row.Tree is { } t ? $", tree:\"{t}\"" : string.Empty;
            lines.Add(BoardRenderer.Row(new BoardItem(
                row.Ref,
                row.Kind,
                ItemStatus.InProgress,
                row.Title,
                DoingFor: Ago(fact?.StartedAt),
                Evidence: EvidenceOf(fact))));
            lines.AddRange(BriefRenderer.Wrap(
                "      lapsed  ", $"{Glyph.Ago(Since(row.LapsedAt))}, last held by {Glyph.Flat(row.Holder)}", 14));
            lines.AddRange(BriefRenderer.Wrap(
                "      resume  ", $"work_status(ref:\"{callable}\", to:\"in_progress\"{tree}) — resume or take over", 14));
        }

        lines.Add(string.Empty);
        return lines;
    }

    /// <summary>doc 06 §3 — the shape, indented, with a rollup on every container.</summary>
    public async Task<string> TreeAsync(
        ScopeResult.Found scope,
        int depth,
        IReadOnlyCollection<string> statuses,
        bool includeCounts,
        CancellationToken cancellationToken = default)
    {
        var keep = new HashSet<ItemStatus>();
        foreach (var name in statuses)
        {
            if (!Transitions.TryParseStatus(name, out var parsed))
            {
                return Refusal.Blocked(
                    $"work_tree(status:\"{string.Join(",", statuses)}\") on {scope.Item.Ref}.",
                    $"\"{name}\" is not a status",
                    $"work_tree(scope:\"{scope.Item.Ref}\", status:\"…\") with any of: "
                    + string.Join(", ", Enum.GetValues<ItemStatus>().Select(Transitions.Name)));
            }

            keep.Add(parsed);
        }

        var subtree = await queries.SubtreeAsync(scope.Item.Id, cancellationToken);
        if (subtree.Count == 0)
        {
            return $"TREE  {scope.Item.Ref} is empty.";
        }

        var root = subtree.First(n => n.Id == scope.Item.Id);
        var facts = await FactsAsync(subtree.Select(n => n.Id), cancellationToken);
        var blocked = await BlockedByAsync(scope.WorkspaceId, [scope.Item.Id], cancellationToken);
        var waiting = await WaitingOnAsync(scope.WorkspaceId, [scope.Item.Id], cancellationToken);

        var nodes = subtree
            .Where(n => n.Depth - root.Depth <= depth)
            .Where(n => keep.Count == 0 || n.Id == root.Id || keep.Contains(n.Status))
            .ToList();

        var findingsOpen = OpenBelow(subtree, "finding");
        var waitsOpen = OpenBelow(subtree, "wait");

        var lines = new List<string>();
        foreach (var node in nodes)
        {
            facts.TryGetValue(node.Id, out var fact);
            var total = Total(node);
            var rollup = includeCounts
                ? TreeRollup(
                    node.DoneCount,
                    total,
                    waitsOpen.GetValueOrDefault(node.Id),
                    findingsOpen.GetValueOrDefault(node.Id))
                : null;

            lines.Add(BoardRenderer.TreeRow(new TreeItem(
                new BoardItem(
                    node.Ref,
                    node.Kind,
                    node.Status,
                    node.Title,
                    DoingFor: node.Status == ItemStatus.InProgress ? Ago(fact?.StartedAt) : null,
                    Evidence: EvidenceOf(fact),
                    Flags: FlagsFor(node.Id, node.Status, fact, blocked)),
                node.Depth - root.Depth,
                rollup)));

            var indent = new string(' ', (Math.Min(Math.Max(node.Depth - root.Depth, 0), 8) * 2) + 2);
            lines.AddRange(waiting[node.Id].Select(w => indent + w));
        }

        lines.Add(string.Empty);
        lines.Add($"Next: work_next(scope:\"{scope.Item.Ref}\") to act, "
                + $"or work_threads(scope:\"{scope.Item.Ref}\") for what is unclosed.");

        return string.Join("\n", lines);
    }

    /// <summary>
    /// "8/11 done · not counted: 2 open waits, 3 open findings" (mcp-fit/5); either half alone when the other is
    /// empty, null when both are. The open waits and findings are what the "X of Y" leaves out.
    /// </summary>
    internal static string? TreeRollup(long done, long total, int waits, int findings)
    {
        var counted = total > 0 ? $"{done}/{total} done" : null;
        var left = new List<string>();
        if (waits > 0)
        {
            left.Add($"{waits} open wait{(waits == 1 ? "" : "s")}");
        }

        if (findings > 0)
        {
            left.Add($"{findings} open finding{(findings == 1 ? "" : "s")}");
        }

        var open = left.Count > 0 ? $"not counted: {string.Join(", ", left)}" : null;
        return counted is null ? open : open is null ? counted : $"{counted} · {open}";
    }

    /// <summary>
    /// Per container, the unclosed items of <paramref name="kind"/> anywhere below it — what an "X of Y" leaves out
    /// (<see cref="WorkmanQueries.Counted"/>), so the tree prints it beside the rollup instead.
    /// </summary>
    private static Dictionary<Guid, int> OpenBelow(IReadOnlyList<SubtreeNode> subtree, string kind)
    {
        var parents = subtree.ToDictionary(n => n.Id, n => n.ParentId);
        var counts = new Dictionary<Guid, int>();

        foreach (var finding in subtree.Where(n => n.Kind == kind
            && n.Status is not (ItemStatus.Done or ItemStatus.Cancelled or ItemStatus.Superseded)))
        {
            for (var up = finding.ParentId; up is { } id && parents.ContainsKey(id); up = parents[id])
            {
                counts[id] = counts.GetValueOrDefault(id) + 1;
            }
        }

        return counts;
    }

    /// <summary>
    /// doc 01 §3.1. The body is never inlined — it is named as a <c>work://</c> URI, because a
    /// resource link renders as a bare URI in this client and only a named follow-up call retrieves it.
    /// </summary>
    public async Task<string> GetAsync(
        ScopeResult.Found home,
        IReadOnlyList<string> references,
        IReadOnlyCollection<string> include,
        CancellationToken cancellationToken = default,
        string? webBase = null)
    {
        var workspaceId = home.WorkspaceId;
        var resolved = new List<ScopeRef>();
        var assumptions = new List<AssumptionDetailRow>();
        var problems = new List<string>();

        foreach (var reference in references)
        {
            var matches = await board.ResolveAsync(workspaceId, reference.Trim(), cancellationToken);
            switch (matches.Count)
            {
                case 1:
                    resolved.Add(matches[0]);
                    break;
                case > 1:
                    // ACCEPTANCE A-1. Every candidate, the caller's own run first — a single
                    // confidently-named wrong run is worse than naming none, because a careful
                    // agent acts on a callable line and this one is callable.
                    // ws/13: only forms that each resolve to one match alone.
                    var candidates = await board.UniqueRefsAsync(
                        workspaceId, Prefer(matches, home.Item).Take(5), cancellationToken);
                    problems.Add(candidates.Count == 0
                        ? $"✗ \"{reference}\" exists in {matches.Count} runs and no ref names only one "
                          + "→ work_tree() to see where each sits"
                        : $"✗ \"{reference}\" exists in {matches.Count} runs — qualify it "
                          + $"→ work_get(refs:[{string.Join(", ", candidates.Select(c => $"\"{c}\""))}])");
                    break;
                default:
                    var assumed = await board.AssumptionByRefAsync(workspaceId, reference.Trim(), cancellationToken);
                    if (assumed.Count == 1)
                    {
                        assumptions.Add(await CallableAssumptionAsync(workspaceId, assumed[0], cancellationToken));
                        break;
                    }

                    var forms = new List<string>();
                    foreach (var match in assumed.Take(5))
                    {
                        if ((await CallableAssumptionAsync(workspaceId, match, cancellationToken)) is { Qualified: true } named)
                        {
                            forms.Add($"\"{named.QualifiedRef}\"");
                        }
                    }

                    problems.Add(assumed.Count == 0
                        ? $"✗ no item or assumption has ref \"{reference}\" "
                          + $"→ work_search(q:\"{reference}\") or work_tree()"
                        : forms.Count == 0
                            ? $"✗ \"{reference}\" names {assumed.Count} assumptions and no ref names only one "
                              + "→ work_threads(include:\"assumptions\") lists them"
                            : $"✗ \"{reference}\" names {assumed.Count} assumptions across runs — qualify it "
                              + $"→ work_get(refs:[{string.Join(", ", forms)}])");
                    break;
            }
        }

        if (resolved.Count == 0)
        {
            if (assumptions.Count > 0)
            {
                return string.Join("\n", [.. problems, .. assumptions.SelectMany(AssumptionDetail), string.Empty, AssumptionNext(assumptions[0])]);
            }

            return problems.Count == 0
                ? "work_get needs at least one ref → work_next() or work_tree() to find one."
                : string.Join("\n", problems);
        }

        // ws/10: everything below is keyed by item id. Two runs each hold a "2", and keying these
        // on the bare ref rendered both items' criteria and evidence under each of them.
        var ids = resolved.Select(r => r.Id).Distinct().ToList();
        var facts = await FactsAsync(ids, cancellationToken);
        var criteria = (await board.CriteriaAsync(ids, cancellationToken)).ToLookup(c => c.ItemId);
        var links = include.Contains("deps")
            ? await board.LinksAsync(ids, cancellationToken)
            : [];
        var verifications = (await board.VerificationsAsync(ids, cancellationToken)).ToLookup(v => v.ItemId);
        var reports = (await board.ReportsAsync(ids, cancellationToken)).ToLookup(r => r.ItemId);
        var blocked = await BlockedByAsync(workspaceId, ids, cancellationToken);
        var projects = resolved.Where(r => r.Kind == "project").Select(r => r.Id).Distinct().ToList();
        var repos = (projects.Count == 0 ? [] : await board.ProjectReposAsync(projects, cancellationToken))
            .ToLookup(r => r.ProjectId);
        var imports = (await board.ImportsAsync(ids, cancellationToken)).ToLookup(r => r.ItemId);
        var dates = (await board.DatesAsync(ids, cancellationToken)).ToDictionary(r => r.ItemId);
        var now = _clock.GetUtcNow();

        var lines = new List<string>(problems);

        foreach (var item in resolved)
        {
            facts.TryGetValue(item.Id, out var fact);
            var callable = await CallableAsync(item, fact, cancellationToken);

            lines.Add(BoardRenderer.Row(new BoardItem(
                await board.PrintableRefAsync(workspaceId, item.Id, item.Ref, cancellationToken),
                item.Kind,
                item.Status,
                item.Title,
                DoingFor: item.Status == ItemStatus.InProgress ? Ago(fact?.StartedAt) : null,
                Evidence: EvidenceOf(fact),
                Flags: FlagsFor(item.Id, item.Status, fact, blocked))));

            // The head row is the one place this view shortens; a title it cut is printed whole here.
            if (Glyph.Flat(item.Title).Length > Columns.Title)
            {
                lines.AddRange(BriefRenderer.Wrap("  title     ", item.Title, 12));
            }

            if (item.Intent is { Length: > 0 })
            {
                lines.AddRange(BriefRenderer.Wrap("  intent    ", item.Intent, 12));
            }

            if (dates.TryGetValue(item.Id, out var dated))
            {
                lines.AddRange(DateLines(dated, Transitions.IsTerminal(item.Status), now));
            }

            foreach (var repo in repos[item.Id])
            {
                lines.Add($"  repo      {Glyph.Pad(repo.Kind, 6)} {repo.Key}");
            }

            foreach (var imported in imports[item.Id])
            {
                lines.AddRange(BriefRenderer.Wrap(
                    "  imported  ",
                    $"from {imported.Source} by {imported.ImportedBy}, {Glyph.Ago(Since(imported.UpdatedAt))}",
                    12));
                lines.AddRange(BriefRenderer.Wrap("  why       ", imported.Why, 12));
            }

            foreach (var criterion in criteria[item.Id])
            {
                var label = $"  {(criterion.Checked ? "✓" : "✗")} c{criterion.Seq}     ";
                lines.AddRange(BriefRenderer.Wrap(label, criterion.Text, label.Length));
            }

            if (fact is { VerifyManual: true, VerifyCmd: { Length: > 0 } manualCmd })
            {
                lines.AddRange(BriefRenderer.Wrap("  verify    ", $"(manual) {manualCmd}", 12));
            }

            foreach (var verification in verifications[item.Id])
            {
                lines.AddRange(BriefRenderer.Wrap(
                    "  evidence  ",
                    $"{EvidenceText(verification)}, {Glyph.Ago(Since(verification.At))}",
                    12));
            }

            // work_history lists a report as one line; this is the only view that prints its body.
            foreach (var report in reports[item.Id])
            {
                lines.AddRange(BriefRenderer.Wrap(
                    "  report    ",
                    $"attempt {report.N} {report.Status} by {report.AgentName ?? Glyph.None} — {report.Raw}",
                    12));
            }

            // The other end prints bare inside this item's run, otherwise as a ref that resolves to it alone, as the
            // ← flag above does: a link survives work_move, and a bare 1.1 would read as this run's own.
            foreach (var link in links.Where(l => l.FromId == item.Id || l.ToId == item.Id))
            {
                var outgoing = link.FromId == item.Id;
                var (otherId, otherRef, otherScope) = outgoing
                    ? (link.ToId, link.ToRef, link.ToScopeId)
                    : (link.FromId, link.FromRef, link.FromScopeId);
                var other = otherScope == item.RefScopeId
                    ? otherRef
                    : await board.PrintableRefAsync(workspaceId, otherId, otherRef, cancellationToken);
                var arrow = outgoing
                    ? $"{link.Type.ToString().ToLowerInvariant()} → {other}"
                    : $"← {other} {link.Type.ToString().ToLowerInvariant()} this ({link.FromStatus.ToString().ToLowerInvariant()})";
                lines.Add($"  link      {arrow}");
            }

            // doc 01 §8: templates are undiscoverable, so a tool that names an item prints the whole
            // URI for both projections rather than leaving the model to compose the second one.
            lines.Add($"  uri       {WorkUris.Item(callable)}");
            lines.Add($"  brief     {WorkUris.ItemBrief(callable)} — read it with ReadMcpResourceTool");

            if (webBase is not null && await board.LinkRefAsync(workspaceId, item.Id, cancellationToken) is { Length: > 0 } fullRef)
            {
                lines.Add($"  web       {WebLinks.Link(webBase, fullRef)}");
            }
        }

        lines.AddRange(assumptions.SelectMany(AssumptionDetail));

        facts.TryGetValue(resolved[0].Id, out var head);
        var next = await CallableAsync(resolved[0], head, cancellationToken);

        lines.Add(string.Empty);
        lines.Add(Transitions.IsTerminal(resolved[0].Status)
            ? $"Next: work_next() for what is ready — {next} is already {Transitions.Name(resolved[0].Status)}; "
              + $"work_create(items:[{{kind:\"followup\", parent:\"{next}\", title:\"…\", verify_cmd:\"…\", criteria:[…]}}]) "
              + "to carry more work forward."
            : $"Next: work_status(ref:\"{next}\", to:\"in_progress\") to start it, "
              + $"or work_brief(scope:\"{next}\", for:\"worker\") to hand it over.");

        return string.Join("\n", lines);
    }

    /// <summary>
    /// deadlines/2: the dates as written (a day carries the zone it is read in), whether an open item is overdue or not
    /// yet actionable now, the due's slips and a late close. Nothing at all for an item without dates.
    /// </summary>
    private static IEnumerable<string> DateLines(ItemDatesRow dates, bool closed, DateTimeOffset now)
    {
        var set = new List<string>();
        if (dates.Due is { } due)
        {
            set.Add($"due {due}" + (dates.DueIsDay ? $" ({dates.Zone})" : string.Empty)
                    + (!closed && dates.DueEnd is { } end && end <= now ? ", overdue" : string.Empty));
        }

        if (dates.NotBefore is { } notBefore)
        {
            set.Add($"not_before {notBefore}" + (dates.NotBeforeIsDay ? $" ({dates.Zone})" : string.Empty)
                    + (!closed && dates.NotBeforeStart is { } start && start > now ? ", not yet actionable" : string.Empty));
        }

        if (dates.FollowUp is { } followUp)
        {
            set.Add($"follow_up {followUp}" + (dates.FollowUpIsDay ? $" ({dates.Zone})" : string.Empty)
                    + (dates.FollowUpEnd is { } chase && chase <= now ? ", chase overdue" : string.Empty));
        }

        var history = new List<string>();
        if (dates.Slips > 0)
        {
            history.Add($"slipped {dates.Slips}× (due moved later)");
        }

        if (dates.Late)
        {
            history.Add($"late — closed {dates.ClosedAt!.Value.UtcDateTime:yyyy-MM-dd HH:mm} UTC, after its due");
        }

        if (set.Count > 0)
        {
            yield return $"  dates     {string.Join(" · ", set)}";
        }

        if (history.Count > 0)
        {
            yield return $"  {(set.Count > 0 ? "         " : "dates    ")} {string.Join(" · ", history)}";
        }
    }

    public Task<string> SearchAsync(
        Guid workspaceId,
        string query,
        int limit,
        CancellationToken cancellationToken = default)
        => SearchAsync(workspaceId, query, limit, null, cancellationToken);

    /// <summary>
    /// An item row is unchanged from the items-only search. Any other hit has no detail view of its
    /// own under <c>work_get</c> except an assumption, so its row names its kind and is followed by the
    /// call that prints it whole: a scoped rule's worker brief (every rule in scope, uncapped, and
    /// reading it consumes nothing), the conventions for a workspace rule, the history of a note's item.
    /// A caller without <c>work_history</c> (a worker) gets the note whole under its row instead, and
    /// <c>work_get</c> on the item it is on.
    /// </summary>
    public async Task<string> SearchAsync(
        Guid workspaceId,
        string query,
        int limit,
        ScopeResult.Found? scope,
        CancellationToken cancellationToken = default)
        => await SearchAsync(workspaceId, query, limit, scope, history: true, cancellationToken);

    public Task<string> SearchAsync(
        Guid workspaceId,
        string query,
        int limit,
        ScopeResult.Found? scope,
        bool history,
        CancellationToken cancellationToken = default)
        => SearchAsync(workspaceId, query, limit, 0, scope, history, cancellationToken);

    /// <summary>work_search's page when the caller names none; a More line names any other.</summary>
    public const int SearchDefaultLimit = 10;

    /// <summary>
    /// One page of hits, <paramref name="after"/> skipped. A first page holding every hit prints as it always did;
    /// any other prints its range of the total and ends with the call for the next page (doc 16 §5).
    /// </summary>
    public async Task<string> SearchAsync(
        Guid workspaceId,
        string query,
        int limit,
        int after,
        ScopeResult.Found? scope,
        bool history,
        CancellationToken cancellationToken = default)
    {
        var hits = await queries.SearchAsync(workspaceId, query, limit, after, scope?.Item.Id, false, cancellationToken);
        var at = scope is null ? null : await CallableAsync(scope.Item, cancellationToken);
        var under = at is null ? string.Empty : $" under {at}";
        var total = hits.Count > 0
            ? (int)hits[0].Total
            : after > 0
                ? (int)((await queries.SearchAsync(workspaceId, query, 1, 0, scope?.Item.Id, false, cancellationToken))
                    .FirstOrDefault()?.Total ?? 0)
                : 0;
        var end = after + hits.Count;
        var more = end < total;

        string Call(int from)
            => $"work_search(q:\"{Glyph.Flat(query).Replace("\"", "\\\"", StringComparison.Ordinal)}\""
               + (limit != SearchDefaultLimit ? $", limit:{limit}" : string.Empty)
               + (at is null ? string.Empty : $", scope:\"{at}\"")
               + (from > 0 ? $", after:{from}" : string.Empty)
               + ")";

        if (hits.Count == 0 && total > 0)
        {
            return $"SEARCH \"{Glyph.Flat(query)}\"{under} — {total} hits; none after row {after}.\n"
                 + $"      {Call(0)} for the first page.";
        }

        if (hits.Count == 0)
        {
            return $"SEARCH \"{Glyph.Flat(query)}\"{under} — no hits.\n"
                 + (scope is null
                     ? "      Try fewer words, or work_tree() to see what is here."
                     : "      Try fewer words, drop the scope, or work_tree() to see what is here.");
        }

        var lines = new List<string>
        {
            $"SEARCH \"{Glyph.Flat(query)}\"{under} — {hits.Count} hits"
            + (more ? ", more hits exist" : string.Empty)
            + (more || after > 0 ? $" ({Paging.Rows(after, end, total)})" : string.Empty),
            string.Empty,
        };
        string? first = null;

        foreach (var hit in hits)
        {
            // doc 13: a printed ref is one the caller can pass back, so a ref other items share is qualified.
            if (hit.Source == "item")
            {
                var printed = await board.PrintableRefAsync(workspaceId, hit.Id, hit.Ref, cancellationToken);
                first ??= $"work_get(refs:[\"{printed}\"])";
                lines.Add($"{Glyph.Pad(Glyph.Flat(printed), 18)}  "
                          + $"{Glyph.Pad(Glyph.Row(hit.Title, 30), 30)}  "
                          + Glyph.Row(hit.Snippet, 40));
                continue;
            }

            var owner = hit.ScopeId is { } ownerId
                ? await board.PrintableRefAsync(workspaceId, ownerId, hit.ScopeRef ?? string.Empty, cancellationToken)
                : null;

            var assumption = hit.Source == "assumption"
                ? await board.CallableAssumptionRefAsync(workspaceId, hit.Ref, cancellationToken)
                : null;

            (string handle, string? route) = hit.Source switch
            {
                "assumption" => (assumption!, $"work_get(refs:[\"{assumption}\"])"),
                "constraint" => (hit.Ref, owner is null
                    ? $"read {WorkUris.Conventions}"
                    : $"read {WorkUris.ItemBrief(owner)}"),
                _ when !history => (owner ?? "—", owner is null ? null : $"work_get(refs:[\"{owner}\"])"),
                _ => (owner ?? "—", owner is null ? "work_history()" : $"work_history(scope:\"{owner}\")"),
            };

            first ??= route;
            lines.Add($"{Glyph.Pad(Glyph.Flat(handle), 18)}  "
                      + $"{Glyph.Pad($"{hit.Source} · {hit.Tag}", 30)}  "
                      + Glyph.Row(hit.Snippet, 40));
            if (route is not null)
            {
                lines.Add($"{new string(' ', 20)}→ {route}");
            }

            if (hit.Source == "note" && !history)
            {
                lines.AddRange(BriefRenderer.Wrap($"{new string(' ', 20)}note: ", hit.Title, 26));
            }
        }

        lines.Add(string.Empty);
        lines.Add(first is null ? "Next: nothing to open — each note is printed whole above." : $"Next: {first} on a hit.");
        if (more)
        {
            lines.Add($"More hits exist past these {hits.Count} of {total}: page on, or add words or a scope to narrow.");
            lines.AddRange(Paging.More(string.Empty, Call(end), end));
        }

        return string.Join("\n", lines);
    }

    /// <summary>doc 01 §3.1 — everything unclosed that is not a task, each line with its own call.</summary>
    public async Task<string> ThreadsAsync(
        ScopeResult.Found scope,
        IReadOnlyCollection<string> include,
        CancellationToken cancellationToken = default)
    {
        var rowList = (await ThreadsAsync(scope, include, rows: true, cancellationToken)).Select(r => r.Lines).ToList();
        // A wrapped row spans several lines, so the header counts rows, not lines.
        var rows = rowList.Count;
        var lines = rowList.SelectMany(row => row).ToList();

        if (lines.Count == 0)
        {
            return $"THREADS  nothing unclosed under {scope.Item.Ref}.\n"
                 + $"         work_next(scope:\"{scope.Item.Ref}\") for what to do instead.";
        }

        lines.Insert(0, string.Empty);
        lines.Insert(0, $"THREADS  {rows} unclosed under {scope.Item.Ref}");
        return string.Join("\n", lines);
    }

    /// <summary>work_threads' rows per page when the caller names none; a More line names any other.</summary>
    public const int ThreadsDefaultLimit = 100;

    /// <summary>mcp-fit/2 — what one <c>work_threads</c> page may print, header and footer aside.</summary>
    public const int ThreadsPageBudget = 16_000;

    /// <summary>
    /// <c>work_threads</c>, bounded (mcp-fit/2). A selection that fits one page prints exactly as
    /// <see cref="ThreadsAsync(ScopeResult.Found, IReadOnlyCollection{string}, CancellationToken)"/> does. One
    /// that does not, over more than one kind, prints a count per kind and the call that reads each; a
    /// single kind, or any call with <paramref name="after"/>, prints a page of at most
    /// <paramref name="limit"/> rows and <see cref="ThreadsPageBudget"/> characters, and the call that
    /// reads the next one. Every row is reachable; none is cut.
    /// </summary>
    public async Task<string> ThreadsAsync(
        ScopeResult.Found scope,
        IReadOnlyCollection<string> include,
        int limit,
        int after,
        CancellationToken cancellationToken = default)
    {
        var all = await ThreadsAsync(scope, include, rows: true, cancellationToken);
        static int Size(ThreadRow row) => row.Lines.Sum(l => l.Length + 1);
        var whole = all.Sum(Size);

        if (after <= 0 && all.Count <= limit && whole <= ThreadsPageBudget)
        {
            return await ThreadsAsync(scope, include, cancellationToken);
        }

        var at = await CallableAsync(scope.Item, cancellationToken);
        string Call(string? kinds, int? from)
            => $"work_threads(scope:\"{at}\""
               + (kinds is null ? string.Empty : $", include:\"{kinds}\"")
               + (from is { } && limit != ThreadsDefaultLimit ? $", limit:{limit}" : string.Empty)
               + (from is { } f ? $", after:{f}" : string.Empty)
               + ")";

        var byKind = all.GroupBy(r => r.Kind).ToList();
        if (after <= 0 && byKind.Count > 1)
        {
            var summary = new List<string>
            {
                $"THREADS  {all.Count} unclosed under {scope.Item.Ref} — too many for one page "
                + $"({whole / 1000}k characters); read them by kind:",
                string.Empty,
            };
            summary.AddRange(byKind.Select(g =>
                $"  {Glyph.Pad(g.Key, 12)} {g.Count(),5}  — {Call(g.Key, null)}"));
            summary.Add(string.Empty);
            summary.Add($"Next: {Call(byKind[0].Key, null)}; a long kind pages on with after:.");
            return string.Join("\n", summary);
        }

        var included = include.Count == 0 ? null : string.Join(",", include);
        var start = Math.Clamp(after, 0, all.Count);
        var page = new List<ThreadRow>();
        var used = 0;
        foreach (var row in all.Skip(start))
        {
            if (page.Count == limit || (page.Count > 0 && used + Size(row) > ThreadsPageBudget))
            {
                break;
            }

            page.Add(row);
            used += Size(row);
        }

        if (page.Count == 0)
        {
            return $"THREADS  {all.Count} unclosed under {scope.Item.Ref}; none after row {start}.\n"
                 +$"         {Call(included, null)} for the first page.";
        }

        var end = start + page.Count;
        var lines = new List<string>
        {
            $"THREADS  {Paging.Rows(start, end, all.Count)} unclosed under {scope.Item.Ref}"
            + (included is null ? string.Empty : $" ({included})"),
            string.Empty,
        };
        lines.AddRange(page.SelectMany(r => r.Lines));
        if (end < all.Count)
        {
            lines.Add(string.Empty);
            lines.AddRange(Paging.More(string.Empty, Call(included, end), end));
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// What <c>work_threads</c> lists, plus the expired claims its attention block names that no
    /// stale row already covers — the housekeeping prompt's count, so the number on the button is the
    /// number of rows the agent it starts will see.
    /// </summary>
    public async Task<int> UnclosedCountAsync(ScopeResult.Found scope, CancellationToken cancellationToken = default)
        => (await UnclosedCountAsync(scope.WorkspaceId, [scope.Item.Id], cancellationToken)).GetValueOrDefault(scope.Item.Id);

    /// <summary>
    /// <see cref="UnclosedCountAsync(ScopeResult.Found, CancellationToken)"/> for many scopes, each source read once
    /// for all of them: one row per row <see cref="ThreadsAsync"/> renders from the same queries, so the count
    /// needs none of the rendering's own lookups.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, int>> UnclosedCountAsync(
        Guid workspaceId,
        IReadOnlyCollection<Guid> scopeIds,
        CancellationToken cancellationToken = default)
    {
        var assumptions = await board.AssumptionsAsync(workspaceId, scopeIds, true, cancellationToken);
        var threads = await queries.OpenThreadsUnderAsync(workspaceId, scopeIds, cancellationToken);
        var notes = await board.UnconsumedNotesAsync(workspaceId, scopeIds, cancellationToken);
        var deps = await queries.UnclosedDependenciesAsync(scopeIds, cancellationToken);
        var stale = await board.StaleInProgressAsync(scopeIds, StaleHours, cancellationToken);
        var expired = await board.ExpiredClaimsAsync(scopeIds, cancellationToken);

        return scopeIds.Distinct().ToDictionary(
            id => id,
            id =>
            {
                var staleIds = stale[id].Select(s => s.Id).ToHashSet();
                return assumptions[id].Count()
                    + threads[id].Count(t => t.Type is "finding" or "followup")
                    + notes[id].Count(n => n.ToItemId is not null)
                    + deps[id].Count()
                    + staleIds.Count
                    + expired[id].Count(c => !staleIds.Contains(c.ItemId));
            });
    }

    /// <summary>
    /// One entry per thread, each the lines it renders to. Named <c>ThreadsAsync</c> because the
    /// <c>Glyph.Row</c> allow-list in NoClipSourceTests is keyed by method name.
    /// </summary>
    private async Task<IReadOnlyList<ThreadRow>> ThreadsAsync(
        ScopeResult.Found scope,
        IReadOnlyCollection<string> include,
        bool rows,
        CancellationToken cancellationToken)
    {
        var wanted = include.Count == 0 ? AllThreads : include;
        var found = new List<IReadOnlyList<string>>();
        var kinds = new List<string>();
        void Tag(string kind) => kinds.AddRange(Enumerable.Repeat(kind, found.Count - kinds.Count));

        if (wanted.Contains("assumptions"))
        {
            var assumptions = await board.AssumptionsAsync(scope.WorkspaceId, scope.Item.Id, true, cancellationToken);
            var shared = assumptions.GroupBy(a => a.Ref, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            // An assumption has no detail view, so this is where its statement is read whole.
            found.AddRange(assumptions.Select(a => WrappedRow(
                $"{Glyph.Pad(shared.Contains(a.Ref) ? a.Callable : a.Ref, 6)}  {Glyph.Pad("assum", 6)}  ",
                a.Statement,
                $"{Glyph.Pad(a.Evidence.ToString().ToLowerInvariant(), 9)}  "
                + $"— work_assume(ref:\"{a.Callable}\", resolve:\"confirmed\", evidence:\"…\")").ToList()));
            Tag("assumptions");
        }

        var threads = await queries.OpenThreadsAsync(scope.WorkspaceId, scope.Item.Id, cancellationToken);

        if (wanted.Contains("findings"))
        {
            found.AddRange(threads.Where(t => t.Type == "finding").Select(t => (IReadOnlyList<string>)[
                $"{Glyph.Pad(t.Ref, 6)}  {Glyph.Pad("find", 6)}  "
                + $"{Glyph.Pad(Glyph.Row(t.Text, 46), 46)}  "
                + $"— work_status(ref:\"{t.Ref}\", to:\"done\")"]));
            Tag("findings");
        }

        if (wanted.Contains("followups"))
        {
            found.AddRange(threads.Where(t => t.Type == "followup").Select(t => (IReadOnlyList<string>)[
                $"{Glyph.Pad(t.Ref, 6)}  {Glyph.Pad("foll", 6)}  "
                + $"{Glyph.Pad(Glyph.Row(t.Text, 46), 46)}  "
                + $"— work_status(ref:\"{t.Ref}\", to:\"in_progress\")"]));
            Tag("followups");
        }

        if (wanted.Contains("notes"))
        {
            // Only the worker brief of its addressee consumes a note (Housekeeping.ConsumeNotesAsync),
            // so a note with no addressee is a record that never closes — not a thread.
            var notes = await board.UnconsumedNotesAsync(scope.WorkspaceId, scope.Item.Id, cancellationToken);
            // A note has no detail view and its brief consumes it, so its body is printed whole here.
            foreach (var n in notes.Where(n => n.ToItemId is not null))
            {
                found.Add(WrappedRow(
                    $"{Glyph.Pad(n.ToRef!, 6)}  {Glyph.Pad("note", 6)}  ",
                    n.Body,
                    $"— work_brief(scope:\"{await AddresseeRefAsync(scope.WorkspaceId, n, cancellationToken)}\", "
                    + "for:\"worker\") consumes it").ToList());
            }
            Tag("notes");
        }

        if (wanted.Contains("deps"))
        {
            foreach (var d in await queries.UnclosedDependenciesAsync(scope.Item.Id, cancellationToken))
            {
                var (waiting, on) = await DependencyRefsAsync(scope, d, cancellationToken);
                found.Add([
                    $"{Glyph.Pad(waiting, 6)}  {Glyph.Pad("dep", 6)}  "
                    + $"{Glyph.Pad($"waiting on {on} ({d.Status.ToString().ToLowerInvariant()})", 46)}  "
                    + $"— work_status(ref:\"{on}\", to:\"done\") or work_link to re-point it"]);
            }
            Tag("deps");
        }

        if (wanted.Contains("stale"))
        {
            var stale = await board.StaleInProgressAsync(scope.Item.Id, StaleHours, cancellationToken);
            found.AddRange(stale.Select(s => (IReadOnlyList<string>)[
                $"{Glyph.Pad(s.Ref, 6)}  {Glyph.Pad("stale", 6)}  "
                + $"{Glyph.Pad($"in_progress {Glyph.Age(Since(s.StartedAt))}, no live claim", 46)}  "
                + $"— work_status(ref:\"{s.Ref}\", to:\"in_progress\") to retake it"]));
            Tag("stale");
        }

        return [.. found.Zip(kinds, (lines, kind) => new ThreadRow(kind, lines))];
    }

    private sealed record ThreadRow(string Kind, IReadOnlyList<string> Lines);

    /// <summary>doc 01 §5 — the mechanical half of the plan audit; every row carries its fix.</summary>
    public async Task<string> AuditAsync(
        ScopeResult.Found scope,
        CancellationToken cancellationToken = default)
    {
        // mcp-fit/1: every ref outside the scope the reader numbers in prints run-qualified.
        var home = scope.Item.RefScopeId;
        var homeRef = await HomeRefAsync(scope.Item, cancellationToken);
        var rows = new List<AuditRow>();
        rows.AddRange(await board.ForcedTransitionsAsync(scope.Item.Id, cancellationToken, home));
        rows.AddRange(await board.NeverRedAsync(scope.Item.Id, cancellationToken, home));
        rows.AddRange(await board.SupersededStillReferencedAsync(scope.Item.Id, cancellationToken, home));
        rows.AddRange(await board.UncoveredRiskAsync(scope.Item.Id, cancellationToken, home));
        rows.AddRange(await board.RouteLessConstraintsAsync(scope.WorkspaceId, scope.Item.Id, cancellationToken));
        rows.AddRange(await board.DueAfterParentAsync(scope.Item.Id, cancellationToken, home));

        foreach (var unverified in await board.DoneUnverifiedAsync(scope.Item.Id, cancellationToken))
        {
            var shown = ShownRef(unverified.Ref, unverified.QualifiedRef, homeRef);
            rows.Add(new AuditRow(
                "done-unverified",
                shown,
                "closed with no passing orchestrator verification",
                $"work_verify(ref:\"{shown}\", result_line:\"…\", run_by:\"orchestrator\")"));
        }

        // C343: a close on a person's word is listed apart from both of the above, never as either.
        foreach (var confirmed in await board.DoneConfirmedAsync(scope.Item.Id, cancellationToken))
        {
            var shown = ShownRef(confirmed.Ref, confirmed.QualifiedRef, homeRef);
            rows.Add(new AuditRow(
                "done-confirmed",
                shown,
                $"closed on a person's confirmation, not a verification — {Confirmed.Text(confirmed.ConfirmedBy, confirmed.Quote)}",
                $"work_verify(ref:\"{shown}\", command:\"…\", result_line:\"…\", run_by:\"orchestrator\") if it can be "
                + "checked by a run; otherwise it stands on their word, on the record"));
        }

        // doc 16 §3: one section per basis that is not the plan — each stood on something, and says what.
        foreach (var deviated in await board.DoneDeviatedAsync(scope.Item.Id, cancellationToken))
        {
            var shown = ShownRef(deviated.Ref, deviated.QualifiedRef, homeRef);
            rows.Add(deviated.Basis == EvidenceBasis.Inherited
                ? new AuditRow(
                    "done-inherited",
                    shown,
                    $"closed on another item's verification, not its own — {Deviated.Inherited(deviated.InheritedFrom, deviated.Reason)}",
                    $"work_verify(ref:\"{shown}\", command:\"…\", result_line:\"…\", run_by:\"orchestrator\") to run its own "
                    + "check; otherwise it stands on the source's run, on the record")
                : new AuditRow(
                    "done-substitute",
                    shown,
                    $"closed on a substitute check, not its verify_cmd — {Deviated.Substitute(deviated.Command, deviated.Reason)}",
                    $"work_verify(ref:\"{shown}\", result_line:\"…\", run_by:\"orchestrator\") to run the planned check; "
                    + "otherwise it stands on the substitute, on the record"));
        }

        foreach (var dep in await queries.UnclosedDependenciesAsync(scope.Item.Id, cancellationToken))
        {
            var (waiting, on) = await DependencyRefsAsync(scope, dep, cancellationToken, runQualified: true);
            rows.Add(new AuditRow(
                dep.OrderedCorrectly ? "dep-unclosed" : "dep-inverted",
                waiting,
                $"waits on {on} ({dep.Status.ToString().ToLowerInvariant()})"
                + (dep.OrderedCorrectly ? string.Empty : ", which is sequenced after it"),
                $"work_move(ref:\"{on}\", before:\"{waiting}\") or work_link to re-point it"));
        }

        var lines = new List<string>
        {
            $"AUDIT  {scope.Item.Ref} — {rows.Count} mechanical finding(s)",
            "       Checks #3 (duplicate refs) and #2 (dangling deps) cannot fail here: "
            + "the schema refuses them.",
            "       #4 load-bearing facts and #8 shape need an agent — spend the budget there.",
            string.Empty,
        };

        if (rows.Count == 0)
        {
            lines.Add("  nothing mechanical to report.");
        }

        foreach (var group in rows.GroupBy(r => r.Check))
        {
            lines.Add($"{group.Key} ({group.Count()})");
            foreach (var row in group)
            {
                var label = $"  ✗ {Glyph.Pad(Glyph.Flat(row.Ref), 12)} ";
                lines.AddRange(BriefRenderer.Wrap(label, row.Problem, label.Length));
                lines.AddRange(BriefRenderer.Wrap("      → ", row.Route, 8));
            }
        }

        lines.AddRange(RefusalLines(await board.RefusalsAsync(scope.Item.Id, cancellationToken)));

        lines.Add(string.Empty);
        lines.Add("Next: work_update / work_link to fix what this found; "
                + "work_note(kind:\"decision\", body:\"…\") for what you are deliberately not fixing.");

        return string.Join("\n", lines);
    }

    public Task<string> HistoryAsync(
        Guid workspaceId,
        ScopeResult.Found? scope,
        long sinceSeq,
        int limit,
        CancellationToken cancellationToken = default)
        => HistoryAsync(workspaceId, scope, sinceSeq, null, limit, cancellationToken);

    /// <summary>
    /// doc 01 §3.1 — newest first, each row with the time it happened. <paramref name="beforeSeq"/> pages
    /// backwards: the footer names the call that reads the page below this one, so no event is out of
    /// reach however long the stream is (mcp-fit/2). One row more than asked is read only to know
    /// whether that page exists.
    /// </summary>
    public async Task<string> HistoryAsync(
        Guid workspaceId,
        ScopeResult.Found? scope,
        long sinceSeq,
        long? beforeSeq,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var read = await board.EventsAsync(
            workspaceId,
            scope?.Item.Id,
            sinceSeq,
            limit + 1,
            cancellationToken: cancellationToken,
            home: scope?.Item.RefScopeId,
            beforeSeq: beforeSeq);
        var older = read.Count > limit;
        var events = older ? read.Take(limit).ToList() : read;
        if (events.Count == 0)
        {
            return beforeSeq is { } before
                ? $"HISTORY  no events before seq {before}" + (sinceSeq > 0 ? $" and after seq {sinceSeq}." : ".")
                : $"HISTORY  no events after seq {sinceSeq}.";
        }

        var lines = new List<string>
        {
            $"HISTORY  {events.Count} events, newest first (cursor: since_seq:{events[0].Seq})",
            string.Empty,
        };

        // An event has no detail view, so its summary wraps whole under its row.
        foreach (var e in events)
        {
            var label = $"{Glyph.Pad(e.Seq.ToString(), 7)}  "
                        + $"{EventTime(e.At)}  "
                        + $"{Glyph.Pad(Glyph.Flat(e.ItemRef ?? Glyph.None), 6)}  "
                        + $"{Glyph.Pad(Glyph.Flat(e.Kind), 18)}  "
                        + $"{Glyph.Pad(Glyph.Flat(e.Actor), 18)}  ";
            var row = BriefRenderer.Wrap(label, Summary(e), 9);
            lines.AddRange(row.Count > 0 ? row : [label.TrimEnd()]);
        }

        lines.Add(string.Empty);
        if (older)
        {
            var under = scope is null ? string.Empty : $"scope:\"{await CallableAsync(scope.Item, cancellationToken)}\", ";
            var since = sinceSeq > 0 ? $", sinceSeq:{sinceSeq}" : string.Empty;
            lines.Add($"Older: work_history({under}beforeSeq:{events[^1].Seq}{since}) for the events before these.");
        }

        lines.Add(events.FirstOrDefault(e => e.ItemRef is not null) is { } surprising
            ? $"Next: work_get(refs:[\"{surprising.ItemRef}\"]) on anything surprising."
            : "Next: work_brief() to orient.");

        return string.Join("\n", lines);
    }

    /// <summary>
    /// doc 16 §4: a <c>refused</c> event is marked as one — <c>✗</c>, the tool and its reason codes — and says how many
    /// identical refusals it stands for when that is more than one.
    /// </summary>
    private static string? Summary(EventRow e)
        => e.Kind != RefusalJournal.Kind
            ? e.Summary
            : $"✗ {e.Summary}" + (e.Count > 1 ? $" ×{e.Count}" : string.Empty);

    /// <summary>
    /// doc 16 §4 — the journalled refusals under the scope, counted per reason code and per tool. Not findings: each
    /// refusal wrote nothing, and its caller was told why; this says how often closes failed, and on what.
    /// </summary>
    private static IEnumerable<string> RefusalLines(IReadOnlyList<RefusalTallyRow> refusals)
    {
        if (refusals.Count == 0)
        {
            yield break;
        }

        yield return string.Empty;
        yield return $"refusals ({refusals.Sum(r => r.Count)}) — not findings: each wrote nothing and told its caller why";

        foreach (var (code, count) in refusals
                     .SelectMany(r => r.Codes.Select(c => (Code: c, r.Count)))
                     .GroupBy(r => r.Code)
                     .Select(g => (g.Key, g.Sum(r => r.Count)))
                     .OrderByDescending(g => g.Item2)
                     .ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            yield return $"  {Glyph.Pad(code, 24)} {count}";
        }

        yield return "  by tool: " + string.Join(", ", refusals
            .GroupBy(r => r.Tool)
            .Select(g => (Tool: g.Key, Count: g.Sum(r => r.Count)))
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Tool, StringComparer.Ordinal)
            .Select(g => $"{g.Tool} {g.Count}"));
    }

    /// <summary>UTC to the minute, the zone spelled as one letter: <c>2026-11-20 15:57Z</c>.</summary>
    public static string EventTime(DateTimeOffset at)
        => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + "Z";

    /// <summary>
    /// doc 02 §8 — the workspace rules plus everything scoped to this item's ancestors, red lines
    /// first. A rule with no <c>route</c> is printed as such: a prohibition the agent cannot obey
    /// is a trap, and naming it is cheaper than discovering it mid-task.
    /// </summary>
    public async Task<string> ConventionsAsync(
        ScopeResult.Found scope,
        CancellationToken cancellationToken = default)
    {
        var rules = await board.ConstraintsAsync(scope.WorkspaceId, scope.Item.Id, cancellationToken);
        if (rules.Count == 0)
        {
            return $"CONVENTIONS  no active constraints in scope for {scope.Item.Ref}.";
        }

        var lines = new List<string> { $"CONVENTIONS  {rules.Count} active in scope for {scope.Item.Ref}", string.Empty };

        foreach (var rule in rules)
        {
            var label = $"{(rule.Kind == ConstraintKind.RedLine ? "!" : "·")} {Glyph.Pad(Glyph.Flat(rule.Ref), 4)}";
            lines.AddRange(BriefRenderer.Wrap(label, rule.Text, label.Length));
            if (rule.Route is { Length: > 0 })
            {
                lines.AddRange(BriefRenderer.Wrap("    → ", rule.Route, 6));
            }
        }

        return string.Join("\n", lines);
    }

    private async Task<Dictionary<Guid, ItemFacts>> FactsAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken)
    {
        var rows = await board.FactsAsync([.. ids], cancellationToken);
        return rows.ToDictionary(r => r.Id);
    }

    /// <summary>
    /// The ref to print where a model will call or read it back: bare while it is unique in the
    /// workspace, qualified once another run holds the same one — a bare <c>work://item/2</c> over
    /// two runs is a refusal waiting to happen (ws/10).
    /// </summary>
    private static string Callable(string reference, ItemFacts? facts)
        => facts is { RefShared: true } ? facts.QualifiedRef : reference;

    /// <summary>
    /// <see cref="Callable"/> for an item that may be a run. A run numbers its own refs, so its
    /// <c>QualifiedRef</c> is its bare ref; the form printed is one checked to resolve to it alone
    /// (<c>autowork/backlog</c>), which is what the ambiguous-ref refusal suggests too (ws/13).
    /// </summary>
    private Task<string> CallableAsync(ScopeRef item, ItemFacts? facts, CancellationToken cancellationToken)
        => board.CallableRefAsync(item, facts is { RefShared: true }, cancellationToken);

    /// <summary>
    /// One verification row as every text view prints it: a confirmation by a person in its own words (C343), never
    /// as a pass or under a runner's name; a run as its mark, the line it printed and who ran it.
    /// </summary>
    internal static string EvidenceText(VerificationRow verification) => verification switch
    {
        { ConfirmedBy.Length: > 0 } => Confirmed.Text(verification.ConfirmedBy, verification.Quote),

        // doc 16 §3: evidence other than the plan says what it is, never dressed as a run of verify_cmd.
        { Basis: EvidenceBasis.Inherited } =>
            $"✓ {Deviated.Inherited(verification.InheritedFrom, verification.Reason)} "
            + $"(recorded by {verification.RunBy.ToString().ToLowerInvariant()})",
        { Basis: EvidenceBasis.Substitute } =>
            $"{(verification.Passed ? "✓" : "✗")} {Deviated.Substitute(verification.Command, verification.Reason)}: "
            + $"{verification.ResultLine} by {verification.RunBy.ToString().ToLowerInvariant()}",
        _ => $"{(verification.Passed ? "✓" : "✗")} {verification.ResultLine} by {verification.RunBy.ToString().ToLowerInvariant()}",
    };

    private static string EvidenceOf(ItemFacts? facts) => facts switch
    {
        null => Glyph.None,
        { CriteriaTotal: > 0 } f => Glyph.Evidence(f.CriteriaChecked, f.CriteriaTotal, f.CriteriaChecked < f.CriteriaTotal),
        { VerificationsPassed: > 0 } => "✓",
        _ => Glyph.None,
    };

    /// <summary>
    /// The <c>← 2.4</c> flag per blocked item: a blocker in the waiting item's run prints bare, one
    /// elsewhere (links are workspace-wide) prints as a ref that resolves to it alone.
    /// </summary>
    private async Task<ILookup<Guid, string>> BlockedByAsync(
        Guid workspaceId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        var printed = new List<(Guid ItemId, string Ref)>();
        foreach (var row in await board.BlockedByAsync(ids, cancellationToken))
        {
            printed.Add((row.ItemId, row.BlockedByScopeId == row.RefScopeId
                ? row.BlockedByRef
                : await board.PrintableRefAsync(workspaceId, row.BlockedById, row.BlockedByRef, cancellationToken)));
        }

        return printed.ToLookup(p => p.ItemId, p => p.Ref);
    }

    /// <summary>
    /// deadlines/3 — per item, "waiting on &lt;ref&gt; &lt;title&gt;" for each open wait that blocks it, with the wait's due
    /// as its chase date. The ref prints as <see cref="BlockedByAsync"/> prints a blocker; the title is printed whole.
    /// </summary>
    private async Task<ILookup<Guid, string>> WaitingOnAsync(
        Guid workspaceId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        var printed = new List<(Guid ItemId, string Text)>();
        foreach (var row in await board.WaitingOnAsync(ids, cancellationToken))
        {
            var reference = row.WaitScopeId == row.RefScopeId
                ? row.WaitRef
                : await board.PrintableRefAsync(workspaceId, row.WaitId, row.WaitRef, cancellationToken);

            printed.Add((row.ItemId, $"waiting on {reference} {Glyph.Flat(row.Title)}"
                                     + (row.Due is { } due ? $", due {due}" : string.Empty)));
        }

        return printed.ToLookup(p => p.ItemId, p => p.Text);
    }

    /// <summary>
    /// A dependency's two ends as printed: the waiting item bare inside the rendered scope's run, the
    /// blocker bare inside the waiting item's run, each otherwise a ref that resolves to it alone.
    /// <paramref name="runQualified"/> (the audit, mcp-fit/1) judges both ends against the rendered scope's
    /// run and prints either one outside it run-qualified, never bare.
    /// </summary>
    private async Task<(string Waiting, string On)> DependencyRefsAsync(
        ScopeResult.Found scope,
        UnclosedDependency dependency,
        CancellationToken cancellationToken,
        bool runQualified = false)
    {
        var waiting = dependency.WaitingScopeId == scope.Item.RefScopeId
            ? dependency.Waiting
            : runQualified
                ? await board.RunQualifiedRefAsync(scope.WorkspaceId, dependency.WaitingId, dependency.Waiting, cancellationToken)
                : await board.PrintableRefAsync(scope.WorkspaceId, dependency.WaitingId, dependency.Waiting, cancellationToken);

        var on = dependency.OnScopeId == (runQualified ? scope.Item.RefScopeId : dependency.WaitingScopeId)
            ? dependency.On
            : runQualified
                ? await board.RunQualifiedRefAsync(scope.WorkspaceId, dependency.OnId, dependency.On, cancellationToken)
                : await board.PrintableRefAsync(scope.WorkspaceId, dependency.OnId, dependency.On, cancellationToken);

        return (waiting, on);
    }

    /// <summary>doc 06 §2 — absent means normal, so only an exception earns a marker.</summary>
    private static IReadOnlyList<string>? FlagsFor(
        Guid itemId,
        ItemStatus status,
        ItemFacts? facts,
        ILookup<Guid, string> blockedBy)
    {
        var flags = new List<string>();

        // doc 11 — who holds it, by session, so two controllers on one token are told apart.
        if (status == ItemStatus.InProgress && facts?.HeldBy is { Length: > 0 } holder)
        {
            flags.Add($"held by {holder}");
        }
        else if (status == ItemStatus.InProgress && facts is { LastHolder: { Length: > 0 } last, LapsedAt: { } lapsed })
        {
            flags.Add(Flag.Unattended(last, Since(lapsed)));
        }

        var blockers = blockedBy[itemId].ToList();
        if (blockers.Count > 0)
        {
            flags.Add(Flag.BlockedBy(string.Join(" ", blockers.Take(2))));
        }

        if (status == ItemStatus.Blocked && facts?.FollowUp is { Length: > 0 } followUp)
        {
            flags.Add(Flag.Chase(followUp));
        }

        if (facts is { RequiresVerify: true, OrchestratorVerifications: 0, Moved: false, Substitutes: > 0 }
            && status is ItemStatus.Done or ItemStatus.Review)
        {
            flags.Add(Flag.Substitute);
        }
        else if (facts is { RequiresVerify: true, OrchestratorVerifications: 0, Moved: false, Inherits: > 0 }
            && status is ItemStatus.Done or ItemStatus.Review)
        {
            flags.Add(Flag.Inherited);
        }
        else if (facts is { RequiresVerify: true, OrchestratorVerifications: 0, Moved: false, Confirmations: > 0 }
            && status is ItemStatus.Done or ItemStatus.Review)
        {
            flags.Add(Flag.Confirmed);
        }
        else if (facts is { RequiresVerify: true, OrchestratorVerifications: 0, Moved: false }
            && status is ItemStatus.Done or ItemStatus.Review)
        {
            flags.Add(Flag.NoVerify);
        }

        if (facts is { ReviewRequired: true } && status is not (ItemStatus.Done or ItemStatus.Cancelled))
        {
            flags.Add(Flag.ReviewRequired);
        }

        if (facts is { Severity: "blocker" }
            && status is not (ItemStatus.Done or ItemStatus.Cancelled or ItemStatus.Superseded))
        {
            flags.Add(Flag.Blocker(facts.ParentRef ?? "this run"));
        }

        if (facts is { OpenChildren: > 0 } && status is ItemStatus.Done or ItemStatus.Review)
        {
            flags.Add(Flag.OpenChildren(facts.OpenChildren));
        }

        if (facts?.Commit is { Length: > 0 } commit && status == ItemStatus.Done)
        {
            flags.Add(commit.Length > 7 ? commit[..7] : commit);
        }

        return flags.Count == 0 ? null : flags;
    }

    private static TimeSpan? Ago(DateTimeOffset? at) => at is { } value ? Since(value) : null;

    private const int ThreadTextWidth = 46;

    /// <summary>
    /// A threads row whose text is the only full copy anywhere. While the text fits its column the
    /// row is the usual one line; a longer text wraps whole and the tail (evidence, route) moves to a
    /// line of its own beneath it, so neither the text nor the call is broken up.
    /// </summary>
    private static IEnumerable<string> WrappedRow(string head, string? text, string tail)
    {
        var flat = Glyph.Flat(text);
        if (flat.Length <= ThreadTextWidth)
        {
            return [$"{head}{Glyph.Pad(flat, ThreadTextWidth)}  {tail}"];
        }

        return [.. BriefRenderer.Wrap(head, flat, head.Length), $"{new string(' ', head.Length)}{tail}"];
    }
}
