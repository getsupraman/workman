namespace Workman.Core.Queries;

public sealed partial class BoardQueries
{
    /// <summary>
    /// <see cref="CallableRefAsync"/> for many items in two commands, whatever their number: the same forms tried in
    /// the same order, each resolved by <see cref="ResolveAsync(Guid, string, CancellationToken)"/>'s predicate. One
    /// read lists every item's parent and project ref, a second resolves every distinct form at once. The single-item
    /// method stays what the MCP tools print; the v1 API batches through this one.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, string>> CallableRefsAsync(
        IReadOnlyCollection<(ScopeRef Item, bool RefShared)> items,
        CancellationToken cancellationToken = default)
        => (await RefFormsAsync([.. items.Select(i => (i.Item, i.RefShared, (string?)null))], cancellationToken))
            .ToDictionary(f => f.Key, f => f.Value.Callable);

    /// <summary>An item's callable ref, and the path its <c>/r</c> link prints (null when no full ref was given).</summary>
    public sealed record RefForms(string Callable, string? Link);

    /// <summary>
    /// <see cref="CallableRefsAsync"/>, and in the same two commands <see cref="LinkRefAsync(Guid, Guid, string, CancellationToken)"/>
    /// for every item given a full ref (ops-feedback/6): the full ref while it resolves to the item alone, else the first of
    /// the callable forms that does. An unshared ref names its item alone in every form, so its full ref stands unchecked.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, RefForms>> RefFormsAsync(
        IReadOnlyCollection<(ScopeRef Item, bool RefShared, string? FullRef)> items,
        CancellationToken cancellationToken = default)
    {
        var forms = new Dictionary<Guid, RefForms>();
        var shared = new List<ScopeRef>();
        var fullRefs = new Dictionary<Guid, string?>();
        foreach (var (item, refShared, fullRef) in items)
        {
            if (refShared)
            {
                shared.Add(item);
                fullRefs[item.Id] = fullRef;
            }
            else
            {
                forms[item.Id] = new RefForms(item.Ref, fullRef);
            }
        }

        if (shared.Count == 0)
        {
            return forms;
        }

        var context = (await ListAsync<FormContext>(
                $"""
                 SELECT i.id AS "Id",
                        (SELECT p.ref FROM item p WHERE p.id = i.parent_id) AS "ParentRef",
                        ({NearestProjectRef}) AS "ProjectRef"
                 FROM   item i
                 WHERE  i.id = ANY(@ids);
                 """,
                new { ids = shared.Select(s => s.Id).Distinct().ToArray() },
                cancellationToken))
            .ToDictionary(c => c.Id);

        // Every item's forms in CallableRefAsync's order: its qualified ref first when it has a scope of its own,
        // then UniqueRefAsync's list.
        var tries = shared.ToDictionary(s => s.Id, s => Forms(s, context.GetValueOrDefault(s.Id)));
        var links = shared.ToDictionary(
            s => s.Id,
            s => fullRefs[s.Id] is { Length: > 0 } fullRef ? [fullRef, .. tries[s.Id]] : new List<string>());

        var lookups = new List<FormLookup>();
        var index = new Dictionary<FormLookup, int>();
        foreach (var form in tries.Values.Concat(links.Values).SelectMany(f => f).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var lookup in Lookups(form))
            {
                if (index.TryAdd(lookup, lookups.Count))
                {
                    lookups.Add(lookup);
                }
            }
        }

        var workspaces = shared.Select(s => s.WorkspaceId).Distinct().ToList();
        var matches = new Dictionary<(Guid Workspace, int Lookup), List<FormMatch>>();
        if (lookups.Count > 0)
        {
            foreach (var hit in await ListAsync<FormMatch>(
                         // ResolveAsync's predicate, with each candidate's qualifiers read once rather than once per
                         // form: the forms of 2,000 items share a handful of leaves, each carried by ~150 items.
                         """
                         WITH f AS (
                           SELECT * FROM unnest(@projects, @qualifiers, @leaves) WITH ORDINALITY AS f(project, qualifier, leaf, n)
                         ), c AS MATERIALIZED (
                           SELECT i.id, i.workspace_id,
                                  i.ref_scope_id = i.id                              AS self_scoped,
                                  i.kind = 'project'                                 AS is_project,
                                  lower(i.ref)                                       AS leaf,
                                  lower(coalesce(s.ref, i.ref))                      AS scoped,
                                  CASE WHEN i.ref_scope_id = i.id THEN lower(p.ref) END AS parent,
                                  ARRAY(SELECT lower(pj.ref) FROM item pj
                                        WHERE  pj.id = ANY(i.ancestors) AND pj.kind = 'project') AS projects
                           FROM   item i
                           LEFT JOIN item s ON s.id = i.ref_scope_id AND s.id <> i.id
                           LEFT JOIN item p ON p.id = i.parent_id
                           JOIN   item_kind k ON k.key = i.kind
                           WHERE  i.workspace_id = ANY(@workspaces)
                             AND  lower(i.ref) = ANY(@leaves)
                         )
                         SELECT c.workspace_id AS "WorkspaceId", f.n::int AS "Lookup", c.id AS "Id",
                                coalesce(c.self_scoped, false) AS "SelfScoped", c.is_project AS "IsProject"
                         FROM   f
                         JOIN   c ON c.leaf = f.leaf
                         WHERE  (f.qualifier IS NULL OR c.scoped = f.qualifier OR c.parent = f.qualifier)
                           AND  (f.project IS NULL OR f.project = ANY(c.projects));
                         """,
                         new
                         {
                             workspaces = workspaces.ToArray(),
                             projects = lookups.Select(l => l.Project).ToArray(),
                             qualifiers = lookups.Select(l => l.Qualifier).ToArray(),
                             leaves = lookups.Select(l => l.Leaf).ToArray(),
                         },
                         cancellationToken))
            {
                var key = (hit.WorkspaceId, hit.Lookup - 1);
                if (!matches.TryGetValue(key, out var ids))
                {
                    matches[key] = ids = [];
                }

                ids.Add(hit);
            }
        }

        IReadOnlyList<Guid> Resolve(Guid workspace, string form)
        {
            IReadOnlyList<FormMatch> Of(FormLookup lookup) => matches.GetValueOrDefault((workspace, index[lookup])) ?? [];

            // ResolveAsync's two narrowings (mcp-fit/1), so a form it resolves to one item is found here too
            // (ops-feedback/6): project/scope/ref names the ref numbered inside, and x/x names the project x itself.
            IReadOnlyList<FormMatch> found = Lookups(form) switch
            {
                [] => [],
                [{ Project: not null } numbered] => Of(numbered) is var hits
                                                    && hits.Any(h => !h.SelfScoped) && hits.Any(h => h.SelfScoped)
                    ? [.. hits.Where(h => !h.SelfScoped)]
                    : hits,
                [var only] => Of(only),
                [var byRun, var byProject] => Of(byRun) is { Count: > 0 } run
                    ? run.Count > 1 && byRun.Qualifier == byRun.Leaf && run.Where(h => h.IsProject).ToList() is [var project]
                        ? [project]
                        : run
                    : Of(byProject),
                _ => throw new InvalidOperationException("a form resolves one way or two"),
            };

            return [.. found.Select(h => h.Id)];
        }

        foreach (var item in shared)
        {
            bool Alone(string form) => Resolve(item.WorkspaceId, form) is [var only] && only == item.Id;

            var qualified = item.QualifiedRef ?? item.Ref;
            forms[item.Id] = new RefForms(
                tries[item.Id].FirstOrDefault(Alone) ?? qualified,
                fullRefs[item.Id] is { Length: > 0 } fullRef ? links[item.Id].FirstOrDefault(Alone) ?? fullRef : null);
        }

        return forms;
    }

    private const string NearestProjectRef =
        """
        SELECT pj.ref
        FROM   item pj
        WHERE  pj.id = ANY(i.ancestors) AND pj.kind = 'project'
        ORDER  BY array_position(i.ancestors, pj.id) DESC
        LIMIT  1
        """;

    /// <summary><see cref="CallableRefAsync"/>'s qualified try, then <see cref="UniqueRefAsync"/>'s forms, in order.</summary>
    private static List<string> Forms(ScopeRef item, FormContext? context)
    {
        var forms = new List<string>();
        if (item.RefScopeId != item.Id)
        {
            forms.Add(item.QualifiedRef ?? item.Ref);
        }

        var unique = new List<string> { item.Ref };
        var qualified = item.QualifiedRef is { Length: > 0 } q ? q : item.Ref;
        unique.Add(qualified);

        if (item.RefScopeId == item.Id)
        {
            if (item.ParentId is not null && context?.ParentRef is { Length: > 0 } parent)
            {
                unique.Add($"{parent}/{item.Ref}");
            }

            unique.Add($"{item.Ref}/{item.Ref}");
        }

        if (context?.ProjectRef is { Length: > 0 } project)
        {
            unique.Add($"{project}/{item.Ref}");
            unique.Add($"{project}/{qualified}");
        }

        forms.AddRange(unique.Distinct(StringComparer.OrdinalIgnoreCase));
        return forms;
    }

    /// <summary>
    /// The lookups <see cref="ResolveAsync(Guid, string, CancellationToken)"/> makes for a form, lower-cased: none for
    /// a malformed one, two for <c>a/b</c> (as a run, else as a project), one otherwise.
    /// </summary>
    private static IReadOnlyList<FormLookup> Lookups(string reference)
    {
        var parts = reference.ToLowerInvariant().Split('/');
        if (parts.Length > 3 || (parts.Length > 1 && parts.Any(p => p.Length == 0)))
        {
            return [];
        }

        return parts switch
        {
            [var leaf] => [new FormLookup(null, null, leaf)],
            [var project, var qualifier, var leaf] => [new FormLookup(project, qualifier, leaf)],
            [var qualifier, var leaf] => [new FormLookup(null, qualifier, leaf), new FormLookup(qualifier, null, leaf)],
            _ => [],
        };
    }

    private sealed record FormLookup(string? Project, string? Qualifier, string Leaf);

    private sealed record FormContext(Guid Id, string? ParentRef, string? ProjectRef);

    private sealed record FormMatch(Guid WorkspaceId, int Lookup, Guid Id, bool SelfScoped, bool IsProject);
}
