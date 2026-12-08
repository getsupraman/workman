using System.ComponentModel;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;
using Workman.Core.Data;
using Workman.Core.Domain;
using Workman.Core.Rendering;

namespace Workman.Core.Writing;

/// <summary>
/// One row of <c>work_create</c>'s batch — decomposition writes 6–20 of these at once. The JSON
/// names are the ones the refusals and the brief print, because a route an agent copies has to be
/// the route the schema accepts (doc 04 §3).
/// </summary>
public sealed record NewItemArg(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("ref")]
    [property: Description("Required under a project or its backlog: a short kebab name, e.g. voice-buffer-cap. "
                           + "Inside any other run, omit it for a number.")]
    string? Ref = null,
    [property: JsonPropertyName("parent")] string? Parent = null,
    [property: JsonPropertyName("intent")] string? Intent = null,
    [property: JsonPropertyName("verify_cmd")] string? VerifyCmd = null,
    [property: JsonPropertyName("criteria")] string[]? Criteria = null,
    [property: JsonPropertyName("risk_tags")] string[]? RiskTags = null,
    [property: JsonPropertyName("priority")] int? Priority = null,
    [property: JsonPropertyName("repo")] RepoArg? Repo = null,
    [property: JsonPropertyName("due")] string? Due = null,
    [property: JsonPropertyName("not_before")] string? NotBefore = null,
    [property: JsonPropertyName("verify_manual")] bool? VerifyManual = null);

/// <summary>One criterion as <c>work_update</c> addresses it: <c>c2</c>, checked, with its evidence.</summary>
public sealed record CriterionArg(
    [property: JsonPropertyName("id")] string? Id = null,
    [property: JsonPropertyName("text")] string? Text = null,
    [property: JsonPropertyName("checked")] bool? Checked = null,
    [property: JsonPropertyName("evidence")] string? Evidence = null);

public sealed record UpdateArgs(
    string? Title = null,
    string? Intent = null,
    string? VerifyCmd = null,
    string[]? RiskTags = null,
    int? Priority = null,
    CriterionArg[]? Criteria = null,
    int? ExpectedRevision = null,
    RepoArg? Repo = null,
    bool? Archived = null,
    RepoArg? Unbind = null,
    bool Take = false,
    string? Due = null,
    string? NotBefore = null,
    bool? VerifyManual = null);

public sealed partial class WorkWriter
{
    /// <summary>
    /// The workspace with this slug, created when missing; a null slug is <c>default</c>. No request creates
    /// its own tenant; this is for seeding one outside a request.
    /// </summary>
    public async Task<Guid> EnsureWorkspaceAsync(string? slug, CancellationToken cancellationToken = default)
    {
        const string sql =
            """
            INSERT INTO workspace (id, slug) VALUES (@id, @slug) ON CONFLICT (slug) DO NOTHING;
            SELECT id FROM workspace WHERE slug = @slug;
            """;

        await using var connection = await _connections.OwnerBypassAsync(Bypass.WorkspaceBinding, cancellationToken);
        return await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
            sql,
            new { id = Guid.CreateVersion7(), slug = string.IsNullOrWhiteSpace(slug) ? "default" : slug.Trim() },
            cancellationToken: cancellationToken));
    }

    /// <summary>
    /// doc 01 §3.2. Batch, because decomposition creates six to twenty items in one call, and the
    /// refusal for a task without a verification command or a done-criterion is the skills'
    /// "a brief that omits done-criteria or a verification command is a defect", made unwritable.
    /// </summary>
    public async Task<WriteResult> CreateAsync(
        Guid workspaceId,
        Actor actor,
        IReadOnlyList<NewItemArg> items,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return WriteResult.No(Refusal.Blocked(
                "work_create with no items.",
                "it takes an array — a decomposition is one call, not twelve",
                "work_create(items:[{kind:\"task\", parent:\"2\", title:\"…\", verify_cmd:\"…\", "
                + "criteria:[\"…\"]}])"));
        }

        await using var tenant = await _connections.TenantAsync(cancellationToken);
        var (connection, transaction) = tenant;

        var ladder = await LadderAsync(connection, transaction, cancellationToken);
        var written = new List<string>();
        var created = new List<(int Line, Guid Id, string Ref, string Tail)>();
        var unnamed = new List<Unmet>();
        var suggested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hints = new List<(int Line, IReadOnlyList<Similar> Items)>();

        foreach (var wanted in items)
        {
            var kind = wanted.Kind?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!ladder.TryGetValue(kind, out var rules))
            {
                return WriteResult.No(Refusal.Blocked(
                    $"work_create(items:[{{kind:\"{wanted.Kind}\"}}]) — no such kind.",
                    $"the ladder is fixed: {string.Join(", ", ladder.Keys.Order())}",
                    "work_create(items:[{kind:\"task\", parent:\"…\", title:\"…\", verify_cmd:\"…\", "
                    + "criteria:[\"…\"]}])"));
            }

            if (Blank(wanted.Title))
            {
                return WriteResult.No(Refusal.Blocked(
                    $"work_create(items:[{{kind:\"{kind}\"}}]) without a title.",
                    "the title is the handle a board row is read by",
                    "work_create(items:[{kind:\"" + kind + "\", title:\"…\", …}])"));
            }

            var shortfall = Shortfall(kind, rules, wanted);
            if (shortfall is not null)
            {
                return WriteResult.No(shortfall);
            }

            var dateCall = $"work_create(items:[{{kind:\"{kind}\", title:\"{Glyph.Row(wanted.Title, 40)}\"}}])";
            var dateExample = $"work_create(items:[{{kind:\"{kind}\", title:\"…\", …, ";
            var (due, notBefore, undated) = ParseDates(dateCall, dateExample, wanted.Due, wanted.NotBefore, "}])");
            if (undated is not null)
            {
                return WriteResult.No(undated);
            }

            var disordered = await DateOrderRefusalAsync(
                connection, transaction, workspaceId, due.Value, notBefore.Value, dateCall, dateExample, "}])", cancellationToken);
            if (disordered is not null)
            {
                return WriteResult.No(disordered);
            }

            if (!Blank(wanted.Ref) && wanted.Ref!.Contains('/'))
            {
                return WriteResult.No(Refusal.Blocked(
                    $"work_create(items:[{{kind:\"{kind}\", ref:\"{wanted.Ref.Trim()}\"}}]) — ref contains '/'.",
                    "'/' is the qualifier separator (project/run/ref), so a ref holding one could never be called back",
                    $"work_create(items:[{{kind:\"{kind}\", ref:\"{SlashFree(wanted.Ref)}\", …}}])",
                    $"work_create(items:[{{kind:\"{kind}\", …}}]) without ref — the server numbers it"));
            }

            var repo = wanted.Repo?.Keys() ?? [];
            if (repo.Count > 0 && kind != "project")
            {
                return WriteResult.No(NotAProject("work_create(items:[{repo:…}])", wanted.Title, kind));
            }

            if (kind == "project" && actor.UserId is { } creator
                && !await InWorkspaceAsync(connection, transaction, workspaceId, creator, cancellationToken))
            {
                return WriteResult.No(Refusal.Blocked(
                    "work_create(items:[{kind:\"project\"}]) — you are not a member of this workspace.",
                    "a project is visible to its members only (doc 02 §15b), and only a member of the workspace can be "
                    + "one: the project would be hidden from you the moment it existed",
                    "work_create(items:[{kind:\"project\", …}]) again once you are a member: an admin of the workspace "
                    + $"invites you (POST /api/admin/tenants/{workspaceId}/invites {{\"role\": \"member\"}}) and you open its link"));
            }

            Guid? parentId = null;
            ScopeRefLite? parent = null;
            var named = false;

            if (!Blank(wanted.Parent))
            {
                var (found, refusal) = await ResolveAsync(workspaceId, wanted.Parent, cancellationToken);
                if (found is null)
                {
                    return WriteResult.No(refusal!);
                }

                parentId = found.Id;
                var row = await LoadAsync(connection, transaction, found.Id, cancellationToken);
                parent = new ScopeRefLite(row.Id, row.Ref, row.RefScopeId);
                named = await NamesItsChildrenAsync(connection, transaction, row, cancellationToken);
            }

            var misplaced = await ParentKindRefusalAsync(
                connection,
                transaction,
                $"work_create(items:[{{kind:\"{kind}\"" + (parent is null ? "}])" : $", parent:\"{parent.Ref}\"}}])"),
                kind,
                parentId,
                allowed => allowed is null
                    ? [$"work_create(items:[{{kind:\"{kind}\", title:\"…\"}}]) — a project is a root; omit parent"]
                    :
                    [
                        $"work_create(items:[{{kind:\"{kind}\", parent:\"<a {allowed} ref>\", title:\"…\"}}])",
                        "work_tree() to see what exists to hang it from",
                    ],
                cancellationToken);
            if (misplaced is not null)
            {
                return WriteResult.No(misplaced);
            }

            var refScope = parent is null
                ? null
                : parent.RefScopeId == parent.Id ? parent.Id : parent.RefScopeId;

            if (named && Blank(wanted.Ref))
            {
                var slug = await FreeSlugAsync(
                    connection, transaction, workspaceId, parent, refScope, rules.ScopesRefs,
                    RefSlug.From(wanted.Title, kind), suggested, cancellationToken);
                suggested.Add(slug);
                unnamed.Add(new Unmet(
                    $"{kind} \"{Glyph.Row(wanted.Title, 60)}\" has no ref: under {parent!.Ref} the ref is the name a "
                    + "human reads, and a number says nothing",
                    $"work_create(items:[{{kind:\"{kind}\", parent:\"{wanted.Parent!.Trim()}\", ref:\"{slug}\", title:\"…\", …}}])"));
            }

            var reference = Blank(wanted.Ref)
                ? await DerivedRefAsync(
                    connection, transaction, workspaceId, parent, refScope, kind, rules.ScopesRefs, cancellationToken)
                : wanted.Ref!.Trim();

            if (!Blank(wanted.Ref)
                && await QualifiedClashAsync(
                    connection, transaction, workspaceId, parent, refScope, rules.ScopesRefs, reference, cancellationToken)
                    is { } clash)
            {
                var free = await FreeSlugAsync(
                    connection, transaction, workspaceId, parent, refScope, rules.ScopesRefs, reference, suggested, cancellationToken);
                return WriteResult.No(QualifiedRefTaken(kind, reference, parent!.Ref, clash, wanted.Parent!.Trim(), free));
            }

            var row2 = new NewRow(
                Guid.CreateVersion7(),
                workspaceId,
                parentId,
                kind,
                reference,
                await NextSeqAsync(connection, transaction, parentId, cancellationToken),
                Glyph.Flat(wanted.Title),
                wanted.Intent,
                wanted.VerifyCmd,
                wanted.RiskTags,
                (short)Math.Clamp(wanted.Priority ?? 0, -9, 9))
            {
                DueOn = due.Value?.Day,
                DueAt = due.Value?.At,
                NotBeforeOn = notBefore.Value?.Day,
                NotBeforeAt = notBefore.Value?.At,
                VerifyManual = wanted.VerifyManual is true,
            };

            // A top-level project the server numbers can meet a project-N it cannot see, one whose members the caller
            // is not among (doc 02 §15b): that number is taken, so it takes the next instead of refusing a ref the
            // caller never chose.
            var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var renumbers = parent is null && rules.ScopesRefs && Blank(wanted.Ref);
            while (true)
            {
                try
                {
                    if (renumbers)
                    {
                        await transaction.SaveAsync(RenumberSavepoint, cancellationToken);
                    }

                    await InsertItemAsync(connection, transaction, row2, cancellationToken);
                    break;
                }
                catch (PostgresException refused) when (refused.ConstraintName == Migrations.ScopeRefUnique.Index
                                                        && renumbers && hidden.Add(reference))
                {
                    await transaction.RollbackAsync(RenumberSavepoint, cancellationToken);
                    reference = await DerivedRefAsync(
                        connection, transaction, workspaceId, parent, refScope, kind, rules.ScopesRefs, cancellationToken, hidden);
                    row2 = row2 with { Ref = reference };
                }
                catch (PostgresException refused) when (refused.ConstraintName == Migrations.ScopeRefUnique.Index)
                {
                    return WriteResult.No(SiblingRefTaken(kind, reference, parent?.Ref));
                }
                catch (PostgresException refused)
                {
                    return WriteResult.No(FromPostgres(refused, $"work_create(items:[{{ref:\"{reference}\"}}])"));
                }
            }

            await CriteriaAsync(connection, transaction, row2.Id, wanted.Criteria ?? [], cancellationToken);

            if (kind == "project")
            {
                await FirstMembersAsync(connection, transaction, workspaceId, row2.Id, actor.UserId, cancellationToken);
            }

            var restored = await UnarchiveForNewWorkAsync(
                connection, transaction, workspaceId, row2.Id, reference, actor, cancellationToken);

            if (repo.Count > 0)
            {
                var (_, taken) = await BindReposAsync(
                    connection, transaction, workspaceId, row2.Id, reference, actor.UserId, repo, cancellationToken);
                if (taken is not null)
                {
                    return WriteResult.No(taken);
                }
            }

            await EventAsync(
                connection, transaction, workspaceId, row2.Id, actor, "created",
                $"{reference} ({kind}) created under {parent?.Ref ?? "—"}: {Glyph.Flat(wanted.Title)}",
                WithDates(
                    repo.Count > 0
                        ? new { kind, parent = parent?.Ref, title = wanted.Title, repo = repo.Select(k => k.Key).ToArray() }
                        : new { kind, parent = parent?.Ref, title = wanted.Title },
                    due.Value,
                    notBefore.Value),
                cancellationToken);

            var tail = $"{Glyph.Pad(Glyph.Kind(kind), 6)}  " + Glyph.Row(wanted.Title, 60);
            created.Add((written.Count, row2.Id, reference, tail));
            written.Add($"{Glyph.Pad(reference, 8)}  {tail}");

            if (repo.Count > 0)
            {
                written.Add($"          {RepoLine(repo)}");
            }

            written.AddRange(restored.Select(r => $"          project {r} unarchived — new work arrived"));

            if (await SimilarOpenAsync(connection, transaction, row2.Id, cancellationToken) is { Count: > 0 } similar)
            {
                hints.Add((written.Count, similar));
                written.Add(string.Empty);
            }
        }

        if (unnamed.Count > 0)
        {
            return WriteResult.No(Refusal.Blocked(
                $"work_create(items:[…]): {unnamed.Count} item(s) under a project or its backlog without a ref. "
                + "Nothing was written.",
                unnamed));
        }

        await transaction.CommitAsync(cancellationToken);

        // doc 13: printed refs must call back. Uniqueness is only checkable once the batch is
        // visible to another connection, so the rows are re-rendered after the commit.
        var firstRef = string.Empty;
        foreach (var (line, id, reference, tail) in created)
        {
            var printed = await board.PrintableRefAsync(workspaceId, id, reference, cancellationToken);
            written[line] = $"{Glyph.Pad(printed, 8)}  {tail}";
            firstRef = firstRef.Length == 0 ? printed : firstRef;
        }

        foreach (var (line, similar) in hints)
        {
            var rows = new List<string>();
            foreach (var other in similar)
            {
                // A row: it carries the ref whose work_get prints the title whole (doc 06, "What may be shortened").
                var head = SimilarHead(await board.PrintableRefAsync(workspaceId, other.Id, other.Ref, cancellationToken));
                var room = SimilarWidth - 4 - head.Length - 2;
                rows.Add(room < 8 ? head : $"{head}  {Glyph.Row(other.Title, room)}");
            }

            written[line] = string.Join("\n    ", rows);
        }

        return WriteResult.Ok(string.Join(
            "\n",
            [
                $"OK  {written.Count} item(s) created",
                .. written.Select(w => $"    {w}"),
                string.Empty,
                $"Next: work_link if any of these depends on another, then work_next() — "
                + $"the frontier has changed. work_status(ref:\"{firstRef}\", to:\"in_progress\") to start.",
            ]));
    }

    /// <summary>
    /// doc 01 §3.2 — a field-level patch with <c>expected_revision</c>, so a concurrent edit is
    /// reported with what actually changed rather than silently overwritten.
    /// </summary>
    public Task<WriteResult> UpdateAsync(
        Guid workspaceId,
        Actor actor,
        string? reference,
        UpdateArgs args,
        CancellationToken cancellationToken = default)
        => JournalledAsync(
            "work_update", workspaceId, actor, UpdateCoreAsync(workspaceId, actor, reference, args, cancellationToken),
            cancellationToken);

    private async Task<WriteResult> UpdateCoreAsync(
        Guid workspaceId,
        Actor actor,
        string? reference,
        UpdateArgs args,
        CancellationToken cancellationToken)
    {
        var (scope, unresolved) = await ResolveAsync(workspaceId, reference, cancellationToken);
        if (scope is null)
        {
            return WriteResult.No(unresolved!);
        }

        var repo = args.Repo?.Keys() ?? [];
        var unbind = args.Unbind?.Keys() ?? [];

        if (args.Take && repo.Count == 0)
        {
            return WriteResult.No(Refusal.Blocked(
                $"work_update({scope.Ref}) — take:true moves a repo, and the call names none.",
                "take moves the keys repo: names from the project that holds them to this one",
                $"work_update(ref:\"{reference}\", repo:{{remote:\"…\", root:\"…\"}}, take:true)"),
                scope.Id,
                RefusalCodes.RepoUnwritable);
        }

        var dateExample = $"work_update(ref:\"{reference}\", ";
        var (dueChange, notBeforeChange, undated) = ParseDates($"work_update({scope.Ref})", dateExample, args.Due, args.NotBefore, ")");
        if (undated is not null)
        {
            return WriteResult.No(undated, scope.Id, RefusalCodes.DateInvalid);
        }

        var patching = Fields(args).Length > 0 || args.RiskTags is not null || args.Criteria is { Length: > 0 }
            || repo.Count > 0 || unbind.Count > 0;

        if (!patching && args.Archived is null)
        {
            return WriteResult.No(Refusal.Blocked(
                $"work_update({scope.Ref}) — nothing changed: the call sets no field and no criterion.",
                "every field it can patch was absent or blank, so there was nothing to write",
                $"work_update(ref:\"{reference}\", criteria:[{{id:\"c1\", checked:true, evidence:\"…\"}}]) "
                + "to tick a criterion",
                $"work_update(ref:\"{reference}\", title:\"…\") — or intent, verify_cmd, risk_tags, priority"),
                scope.Id,
                RefusalCodes.NothingToUpdate);
        }

        await using var tenant = await _connections.TenantAsync(cancellationToken);
        var (connection, transaction) = tenant;

        var item = await LoadAsync(connection, transaction, scope.Id, cancellationToken);

        if (args.ExpectedRevision is { } expected && expected != item.Revision)
        {
            return WriteResult.No(Refusal.Blocked(
                $"work_update({item.Ref}) — expected_revision {expected}, but it is now {item.Revision}.",
                "someone else wrote to this item since you read it",
                $"work_get(refs:[\"{item.Ref}\"]) to see it as it stands, then retry with "
                + $"expected_revision:{item.Revision}"),
                item.Id,
                RefusalCodes.RevisionConflict);
        }

        var (dueBefore, notBeforeBefore) = await DatesAsync(connection, transaction, item.Id, cancellationToken);
        var disordered = await DateOrderRefusalAsync(
            connection,
            transaction,
            item.WorkspaceId,
            dueChange.Set ? dueChange.Value : dueBefore,
            notBeforeChange.Set ? notBeforeChange.Value : notBeforeBefore,
            $"work_update({item.Ref})",
            dateExample,
            ")",
            cancellationToken);
        if (disordered is not null)
        {
            return WriteResult.No(disordered, item.Id, RefusalCodes.DateOrder);
        }

        var unwritable = await CriteriaRefusalAsync(
            connection, transaction, item, args.Criteria ?? [], cancellationToken);
        if (unwritable is not null)
        {
            return WriteResult.No(unwritable, item.Id, RefusalCodes.CriteriaUnwritable);
        }

        if ((repo.Count > 0 || unbind.Count > 0) && item.Kind != "project")
        {
            return WriteResult.No(NotAProject($"work_update({item.Ref})", item.Ref, item.Kind), item.Id, RefusalCodes.NotAProject);
        }

        IReadOnlyList<RepoKey> unbound = [];
        if (unbind.Count > 0)
        {
            unbound = await UnbindReposAsync(
                connection, transaction, item.WorkspaceId, item.Id, item.Ref, actor, unbind, cancellationToken);
        }

        IReadOnlyList<RepoKey> bound = [];
        var moved = new List<string>();
        if (repo.Count > 0)
        {
            if (args.Take)
            {
                var rows = await TakeReposAsync(
                    connection, transaction, item.WorkspaceId, item.Id, item.Ref, actor, repo, cancellationToken);
                moved.AddRange(rows
                    .GroupBy(r => r.ProjectRef)
                    .Select(g => $"    {RepoLine([.. g.Select(r => new RepoKey(r.Kind, r.Key)).Distinct()])} — taken from {g.Key}"
                                 + (g.Count() > g.Select(r => r.Key).Distinct().Count() ? $" ({g.Count()} bindings)" : string.Empty)));
            }

            var (added, taken) = await BindReposAsync(
                connection, transaction, item.WorkspaceId, item.Id, item.Ref, actor.UserId, repo, cancellationToken);
            if (taken is not null)
            {
                return WriteResult.No(taken, item.Id, RefusalCodes.RepoUnwritable);
            }

            bound = added;
        }

        if (args.Archived is not null && item.Kind != "project")
        {
            return WriteResult.No(NotArchivable(item.Ref, item.Kind), item.Id, RefusalCodes.NotAProject);
        }

        var touched = 0;
        if (patching)
        {
            const string sql =
                """
                UPDATE item
                   SET title      = coalesce(@title, title),
                       intent     = coalesce(@intent, intent),
                       verify_cmd = coalesce(@verify, verify_cmd),
                       verify_manual = coalesce(@verify_manual, verify_manual),
                       risk_tags  = coalesce(@risk, risk_tags),
                       priority   = coalesce(@priority, priority),
                       due_on        = CASE WHEN @due_set THEN @due_on::date ELSE due_on END,
                       due_at        = CASE WHEN @due_set THEN @due_at::timestamptz ELSE due_at END,
                       not_before_on = CASE WHEN @nb_set THEN @nb_on::date ELSE not_before_on END,
                       not_before_at = CASE WHEN @nb_set THEN @nb_at::timestamptz ELSE not_before_at END,
                       revision   = revision + 1
                 WHERE id = @id;
                """;

            await using (var command = new NpgsqlCommand(sql, connection, transaction))
            {
                Bind(command, "id", item.Id);
                Bind(command, "title", Blank(args.Title) ? null : Glyph.Flat(args.Title));
                Bind(command, "intent", Blank(args.Intent) ? null : args.Intent);
                Bind(command, "verify", Blank(args.VerifyCmd) ? null : args.VerifyCmd);
                command.Parameters.Add(new NpgsqlParameter("verify_manual", NpgsqlTypes.NpgsqlDbType.Boolean)
                {
                    Value = (object?)args.VerifyManual ?? DBNull.Value,
                });
                Bind(command, "risk", args.RiskTags);
                Bind(command, "priority", args.Priority is { } p ? (short)Math.Clamp(p, -9, 9) : null);
                Bind(command, "due_set", dueChange.Set);
                Bind(command, "due_on", dueChange.Value?.Day);
                Bind(command, "due_at", dueChange.Value?.At);
                Bind(command, "nb_set", notBeforeChange.Set);
                Bind(command, "nb_on", notBeforeChange.Value?.Day);
                Bind(command, "nb_at", notBeforeChange.Value?.At);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            touched = await PatchCriteriaAsync(
                connection, transaction, item.Id, args.Criteria ?? [], cancellationToken);

            await HeartbeatAsync(
                connection,
                transaction,
                item.Id,
                actor,
                await TtlAsync(connection, transaction, item.WorkspaceId, cancellationToken),
                cancellationToken);

            await EventAsync(
                connection, transaction, item.WorkspaceId, item.Id, actor, "updated",
                $"{item.Ref} updated" + (touched > 0 ? $", {touched} criterion(s)" : string.Empty),
                repo.Count > 0
                    ? (object)new { fields = Fields(args), criteria = touched, repo = bound.Select(k => k.Key).ToArray() }
                    : new { fields = Fields(args), criteria = touched },
                cancellationToken);

            await JournalDatesAsync(
                connection, transaction, item.WorkspaceId, item.Id, item.Ref, actor,
                [("due", dueBefore, dueChange), ("not_before", notBeforeBefore, notBeforeChange)],
                cancellationToken);
        }

        var archiveLine = string.Empty;
        if (args.Archived is { } archived)
        {
            var (_, changed) = await ArchiveRowAsync(
                connection, transaction, item.WorkspaceId, item.Id, item.Ref, archived, actor, "work_update",
                cancellationToken);

            archiveLine = (archived, changed) switch
            {
                (true, true) => "    archived — hidden from the dashboard's lists; its ref and repo still open it",
                (true, false) => "    already archived",
                (false, true) => "    unarchived — back in the dashboard's lists",
                _ => "    not archived — nothing to restore",
            };
        }

        await transaction.CommitAsync(cancellationToken);

        List<RepoKey> already = moved.Count > 0 ? [] : [.. repo.Where(k => !bound.Contains(k))];
        var notHeld = unbind.Where(k => !unbound.Contains(k)).ToList();
        return WriteResult.Ok(string.Join(
            "\n",
            [
                patching
                    ? $"OK  {item.Ref}  updated (revision {item.Revision + 1})"
                      + (touched > 0 ? $", {touched} criterion(s) written" : string.Empty)
                    : $"OK  {item.Ref}",
                .. moved,
                .. bound.Count > 0 ? [$"    {RepoLine(bound)} — bound"] : Array.Empty<string>(),
                .. unbound.Count > 0 ? [$"    {RepoLine(unbound)} — unbound"] : Array.Empty<string>(),
                .. notHeld.Count > 0 ? [$"    {RepoLine(notHeld)} — not this project's, nothing removed"] : Array.Empty<string>(),
                .. already.Count > 0 ? [$"    {RepoLine(already)} — already this project's"] : Array.Empty<string>(),
                .. archiveLine.Length > 0 ? [archiveLine] : Array.Empty<string>(),
                string.Empty,
                !patching
                    ? $"Next: work_brief(scope:\"{item.Ref}\") still opens it; work_create under it unarchives it."
                    : repo.Count > 0 && Fields(args).Length == 0 && args.Criteria is not { Length: > 0 }
                    ? $"Next: work_brief(repo:{RepoKeys.Literal(repo)}) — a session in that repo now opens {item.Ref}."
                    : unbind.Count > 0 && Fields(args).Length == 0 && args.Criteria is not { Length: > 0 }
                    ? $"Next: work_update(ref:\"<project>\", repo:{RepoKeys.Literal(unbind)}) binds the repo to the project it belongs to."
                    : $"Next: work_status(ref:\"{item.Ref}\", to:\"done\") when the criteria are met — "
                      + "the guard will tell you what is still missing.",
            ]));
    }

    /// <summary>
    /// doc 01 §3.2 — separate from <c>update</c> because it is the risky one. Fractional
    /// <c>seq</c> means inserting between two siblings rewrites one row, not the tail of the plan.
    /// </summary>
    public async Task<WriteResult> MoveAsync(
        Guid workspaceId,
        Actor actor,
        string? reference,
        string? parent,
        string? before,
        string? after,
        CancellationToken cancellationToken = default)
    {
        var (scope, unresolved) = await ResolveAsync(workspaceId, reference, cancellationToken);
        if (scope is null)
        {
            return WriteResult.No(unresolved!);
        }

        if (Blank(parent) && Blank(before) && Blank(after))
        {
            return WriteResult.No(Refusal.Blocked(
                $"work_move({scope.Ref}) with nowhere to move it.",
                "a move needs a new parent, or a sibling to sit before or after",
                $"work_move(ref:\"{scope.Ref}\", parent:\"<a ref>\")",
                $"work_move(ref:\"{scope.Ref}\", before:\"<a sibling ref>\")"));
        }

        await using var tenant = await _connections.TenantAsync(cancellationToken);
        var (connection, transaction) = tenant;

        var item = await LoadAsync(connection, transaction, scope.Id, cancellationToken);
        var anchorRef = Blank(before) ? after : before;
        Guid? parentId = item.ParentId;
        decimal seq;

        if (!Blank(anchorRef))
        {
            var (anchor, refusal) = await ResolveAsync(workspaceId, anchorRef, cancellationToken);
            if (anchor is null)
            {
                return WriteResult.No(refusal!);
            }

            var anchorRow = await LoadAsync(connection, transaction, anchor.Id, cancellationToken);
            parentId = anchorRow.ParentId;
            seq = await BetweenAsync(
                connection, transaction, anchorRow.Id, parentId, !Blank(before), cancellationToken);
        }
        else
        {
            var (target, refusal) = await ResolveAsync(workspaceId, parent, cancellationToken);
            if (target is null)
            {
                return WriteResult.No(refusal!);
            }

            parentId = target.Id;
            seq = await NextSeqAsync(connection, transaction, parentId, cancellationToken);
        }

        if (parentId != item.ParentId
            && await ParentKindRefusalAsync(connection, transaction, item, parentId, cancellationToken) is { } misplaced)
        {
            return WriteResult.No(misplaced);
        }

        const string sql = "UPDATE item SET parent_id = @parent, seq = @seq, revision = revision + 1 WHERE id = @id;";

        var reparented = parentId != item.ParentId;
        var held = reparented
            ? (await SubtreeClashesAsync(connection, transaction, item.Id, cancellationToken))
                .Select(c => (c.Id, c.OtherId)).ToHashSet()
            : [];

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                sql,
                new { id = item.Id, parent = parentId, seq },
                transaction,
                cancellationToken: cancellationToken));
        }
        catch (PostgresException refused)
        {
            return WriteResult.No(FromPostgres(refused, $"work_move(ref:\"{item.Ref}\")"));
        }

        // ops-feedback/6: the qualified-name guard work_create runs. A collision the rows already held stays as it was.
        if (reparented
            && (await SubtreeClashesAsync(connection, transaction, item.Id, cancellationToken))
                .FirstOrDefault(c => !held.Contains((c.Id, c.OtherId))) is { } clash)
        {
            await transaction.RollbackAsync(cancellationToken);
            var asked = reference!.Trim();
            var call = !Blank(parent) && Blank(anchorRef)
                ? $"work_move(ref:\"{asked}\", parent:\"{parent!.Trim()}\")"
                : $"work_move(ref:\"{asked}\", {(Blank(before) ? "after" : "before")}:\"{anchorRef!.Trim()}\")";
            return WriteResult.No(MoveRefTaken(call, asked, item, clash));
        }

        await EventAsync(
            connection, transaction, item.WorkspaceId, item.Id, actor, "moved",
            $"{item.Ref} moved to seq {seq}",
            new { parent, before, after, seq },
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return WriteResult.Ok(string.Join(
            "\n",
            $"OK  {item.Ref}  moved, seq {seq}",
            string.Empty,
            $"Next: work_tree(scope:\"{parent ?? item.Ref}\") to confirm the shape."));
    }

    /// <summary>
    /// doc 07 §1 — <c>item_kind.allowed_parent_kinds</c> is where an item may sit, and an empty list is a root: project
    /// access keys on the root, so a project moved under another project's run would take that project's membership.
    /// A reorder under the parent it already has is not a new parent and is not checked.
    /// </summary>
    private static Task<string?> ParentKindRefusalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        Guid? parentId,
        CancellationToken cancellationToken)
        => ParentKindRefusalAsync(
            connection,
            transaction,
            $"work_move({item.Ref})",
            item.Kind,
            parentId,
            allowed => allowed is null
                ?
                [
                    $"work_move(ref:\"{item.Ref}\", before:\"<another {item.Kind}>\") reorders it among the {item.Kind}s",
                    $"work_move(ref:\"{item.Ref}/<one of its runs>\", parent:\"<the other {item.Kind}>\") moves its work instead, "
                    + "which then takes that one's access",
                ]
                :
                [
                    $"work_move(ref:\"{item.Ref}\", parent:\"<a {allowed} ref>\")",
                    $"work_move(ref:\"{item.Ref}\", before:\"<a sibling under a {allowed}>\")",
                ],
            cancellationToken);

    /// <summary>
    /// doc 07 §1 — the one placement rule <c>work_create</c>, <c>work_move</c> and <c>work_import</c> share: a kind with
    /// an empty <c>allowed_parent_kinds</c> (a project) is a root and nothing else is, because a root outside every
    /// project has no members and is visible to the whole workspace. <paramref name="routes"/> gets the allowed kinds as
    /// "phase or run", or null for a root kind that was given a parent, and returns the calling tool's working calls.
    /// </summary>
    private static async Task<string?> ParentKindRefusalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string call,
        string kind,
        Guid? parentId,
        Func<string?, string[]> routes,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT array_to_string(k.allowed_parent_kinds, ',') AS "Allowed",
                   p.kind AS "ParentKind", p.ref AS "ParentRef"
            FROM   item_kind k
            LEFT   JOIN item p ON p.id = @parent
            WHERE  k.key = @kind;
            """;

        var row = await connection.QuerySingleAsync<(string Allowed, string? ParentKind, string? ParentRef)>(new CommandDefinition(
            sql,
            new { kind, parent = parentId },
            transaction,
            cancellationToken: cancellationToken));

        var allowed = row.Allowed.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (allowed.Length == 0 ? parentId is null : row.ParentKind is { } parentKind && allowed.Contains(parentKind))
        {
            return null;
        }

        if (allowed.Length == 0)
        {
            return Refusal.Blocked(
                $"{call} — a {kind} sits under nothing, and this would put it under {row.ParentKind} {row.ParentRef}.",
                $"a {kind} is a root; omit parent: who may see it keys on the root, so under another item it would take that "
                + "item's access",
                routes(null));
        }

        return Refusal.Blocked(
            parentId is null
                ? $"{call} — a {kind} cannot sit at the top level, beside the projects."
                : $"{call} — a {kind} cannot sit under {row.ParentKind} {row.ParentRef}.",
            $"a {kind} sits under a {string.Join(" or a ", allowed)}"
            + (parentId is null
                ? "; only a project is a root — anything else at the top level falls outside every project, with no "
                  + "members and visible to the whole workspace"
                : string.Empty),
            routes(string.Join(" or ", allowed)));
    }

    /// <summary>
    /// doc 01 §3.2. The <c>blocks</c> cycle check and the <c>supersedes</c> side effect are U1
    /// triggers — this writes the row and surfaces what Postgres says if it refuses (doc 07 §1).
    /// </summary>
    public async Task<WriteResult> LinkAsync(
        Guid workspaceId,
        Actor actor,
        string? from,
        string? to,
        string? type,
        bool remove,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.TryParse<LinkType>(type?.Replace("_", string.Empty).Trim(), ignoreCase: true, out var linkType)
            || !Enum.IsDefined(linkType))
        {
            return WriteResult.No(Refusal.Blocked(
                $"work_link(type:\"{type}\") — \"{type}\" is not a link type.",
                "five types, and each means something different to the frontier",
                "work_link(from:\"2.4\", to:\"2.5\", type:\"blocks\") — also supersedes, duplicates, "
                + "derived_from, verifies"));
        }

        var (source, sourceRefusal) = await ResolveAsync(workspaceId, from, cancellationToken);
        if (source is null)
        {
            return WriteResult.No(sourceRefusal!);
        }

        var (target, targetRefusal) = await ResolveAsync(workspaceId, to, cancellationToken);
        if (target is null)
        {
            return WriteResult.No(targetRefusal!);
        }

        await using var tenant = await _connections.TenantAsync(cancellationToken);
        var (connection, transaction) = tenant;

        if (remove)
        {
            const string sql =
                """
                DELETE FROM item_link
                 WHERE from_item_id = @from AND to_item_id = @to AND type = @type::link_type;
                """;

            var deleted = await connection.ExecuteAsync(new CommandDefinition(
                sql,
                new { from = source.Id, to = target.Id, type = Pg.Label(linkType) },
                transaction,
                cancellationToken: cancellationToken));

            if (deleted == 0)
            {
                return WriteResult.No(Refusal.Blocked(
                    $"work_link(from:\"{source.Ref}\", to:\"{target.Ref}\", type:\"{Pg.Label(linkType)}\", "
                    + "remove:true) — there is no such link.",
                    "nothing was removed, so nothing changed",
                    $"work_get(refs:[\"{source.Ref}\"], include:\"deps\") to see the links that exist"));
            }

            await EventAsync(
                connection, transaction, workspaceId, target.Id, actor, "unlinked",
                $"{source.Ref} -{Pg.Label(linkType)}-> {target.Ref} removed",
                new { from = source.Ref, to = target.Ref, type = Pg.Label(linkType) },
                cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            return WriteResult.Ok(string.Join(
                "\n",
                $"OK  {source.Ref} -{Pg.Label(linkType)}-> {target.Ref} removed",
                string.Empty,
                "Next: work_next() — the frontier has just changed."));
        }

        try
        {
            await LinkAsync(
                connection, transaction, workspaceId, source.Id, target.Id, linkType, actor, cancellationToken);
        }
        catch (PostgresException refused)
        {
            return WriteResult.No(FromPostgres(
                refused, $"work_link(from:\"{source.Ref}\", to:\"{target.Ref}\", type:\"{Pg.Label(linkType)}\")"));
        }

        await EventAsync(
            connection, transaction, workspaceId, target.Id, actor, "linked",
            $"{source.Ref} -{Pg.Label(linkType)}-> {target.Ref}",
            new { from = source.Ref, to = target.Ref, type = Pg.Label(linkType) },
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return WriteResult.Ok(string.Join(
            "\n",
            $"OK  {source.Ref} -{Pg.Label(linkType)}-> {target.Ref}"
            + (linkType == LinkType.Supersedes ? $"; {target.Ref} is now superseded" : string.Empty),
            string.Empty,
            "Next: work_next() — the frontier has just changed."));
    }

    private static string SlashFree(string reference) => reference.Trim().Trim('/').Replace('/', '-');

    private sealed record ScopeRefLite(Guid Id, string Ref, Guid? RefScopeId);

    private sealed record KindRules(bool RequiresVerify, bool RequiresCriteria, bool ScopesRefs);

    /// <summary>
    /// doc 01 §3.2 — the one creation rule that is a guard rather than a constraint, because it is
    /// about whether the brief is answerable, not about whether the row is well formed.
    /// </summary>
    private static string? Shortfall(string kind, KindRules rules, NewItemArg wanted)
    {
        var unmet = new List<Unmet>();

        if (rules.RequiresVerify && Blank(wanted.VerifyCmd))
        {
            unmet.Add(new Unmet(
                $"a {kind} without a verify_cmd cannot be closed honestly — nothing would judge it",
                $"work_create(items:[{{kind:\"{kind}\", title:\"{Glyph.Flat(wanted.Title)}\", "
                + "verify_cmd:\"dotnet test --filter …\", criteria:[\"…\"]}]) — and it must be a "
                + "command that is RED before the work"));
        }

        if (rules.RequiresCriteria && (wanted.Criteria is null || wanted.Criteria.Length == 0))
        {
            unmet.Add(new Unmet(
                $"a {kind} without done-criteria is a brief nobody can check off",
                $"work_create(items:[{{kind:\"{kind}\", title:\"{Glyph.Flat(wanted.Title)}\", "
                + "criteria:[\"the observable thing that is true when this is done\"]}])"));
        }

        return unmet.Count == 0
            ? null
            : Refusal.Blocked(
                $"work_create(items:[{{kind:\"{kind}\", title:\"{Glyph.Flat(wanted.Title)}\"}}]). "
                + $"{unmet.Count} requirement(s) unmet.",
                unmet);
    }

    private static async Task<Dictionary<string, KindRules>> LadderAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT key                AS "Key",
                   requires_verify    AS "RequiresVerify",
                   requires_criteria  AS "RequiresCriteria",
                   scopes_refs        AS "ScopesRefs"
            FROM   item_kind;
            """;

        var rows = await connection.QueryAsync(new CommandDefinition(
            sql, transaction: transaction, cancellationToken: cancellationToken));

        return rows.ToDictionary(
            r => (string)r.Key,
            r => new KindRules((bool)r.RequiresVerify, (bool)r.RequiresCriteria, (bool)r.ScopesRefs),
            StringComparer.OrdinalIgnoreCase);
    }

    private const string RenumberSavepoint = "work_create_renumber";

    private static async Task<string> DerivedRefAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid workspaceId,
        ScopeRefLite? parent,
        Guid? refScopeId,
        string kind,
        bool scopesRefs,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? taken = null)
    {
        // A run or a project scopes its own refs, so its children number from 1 rather than
        // inheriting a prefix nobody types: `2.3`, not `entity-store.3`.
        Func<int, string> numbered = parent is null
            ? n => $"{kind}-{n}"
            : parent.RefScopeId == parent.Id ? n => $"{n}" : n => $"{parent.Ref}.{n}";

        // Refs the index refused although no row this caller can see holds them, skipped as if they were seen.
        var shape = taken is not { Count: > 0 }
            ? numbered
            : n => Enumerable.Range(1, int.MaxValue - 1).Select(numbered).Where(r => !taken.Contains(r)).ElementAt(n - 1);

        return scopesRefs
            ? await FreeSiblingRefAsync(
                connection, transaction, workspaceId, parent?.Id, refScopeId, shape, cancellationToken)
            : await FreeRefAsync(connection, transaction, workspaceId, refScopeId, shape, cancellationToken);
    }

    /// <summary>
    /// A project and its backlog run hold work a human picks from by name; every other run numbers its
    /// children, because there the number is the plan's order.
    /// </summary>
    private static async Task<bool> NamesItsChildrenAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow parent,
        CancellationToken cancellationToken)
    {
        if (parent.Kind == "project")
        {
            return true;
        }

        if (parent.Kind != "run" || parent.ParentId is not { } holder
            || (await LoadAsync(connection, transaction, holder, cancellationToken)).Kind != "project")
        {
            return false;
        }

        var backlog = await ExistingBacklogRunAsync(connection, transaction, holder, Guid.Empty, cancellationToken);
        return backlog?.Id == parent.Id;
    }

    /// <summary><paramref name="slug"/>, or its first free variant, skipping refs this batch has already suggested.</summary>
    private static Task<string> FreeSlugAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid workspaceId,
        ScopeRefLite? parent,
        Guid? refScopeId,
        bool scopesRefs,
        string slug,
        IReadOnlySet<string> suggested,
        CancellationToken cancellationToken)
    {
        Func<int, string> shape = n => Enumerable.Range(1, int.MaxValue - 1)
            .Select(i => RefSlug.Variant(slug, i))
            .Where(r => !suggested.Contains(r))
            .ElementAt(n - 1);

        return scopesRefs
            ? FreeSiblingRefAsync(connection, transaction, workspaceId, parent?.Id, refScopeId, shape, cancellationToken)
            : FreeRefAsync(connection, transaction, workspaceId, refScopeId, shape, cancellationToken);
    }

    private static async Task CriteriaAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid itemId,
        IReadOnlyList<string> criteria,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            INSERT INTO item_criterion (id, item_id, seq, text, checked)
            VALUES (@id, @item, @seq, @text, false);
            """;

        for (var i = 0; i < criteria.Count; i++)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                sql,
                new { id = Guid.CreateVersion7(), item = itemId, seq = i + 1, text = criteria[i] },
                transaction,
                cancellationToken: cancellationToken));
        }
    }

    /// <summary>
    /// doc 01 §3.2 — an id addresses a criterion that exists; a text with no id appends. A row that
    /// fits neither would write nothing, and an <c>OK</c> over a write that did not happen is the
    /// silent drop this whole server exists to prevent — so the whole patch is refused before
    /// anything is written, naming the ids that exist and the form that appends.
    /// </summary>
    private static async Task<string?> CriteriaRefusalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        IReadOnlyList<CriterionArg> criteria,
        CancellationToken cancellationToken,
        string call = "work_update")
    {
        if (criteria.Count == 0)
        {
            return null;
        }

        const string sql = "SELECT seq FROM item_criterion WHERE item_id = @id ORDER BY seq;";

        var existing = (await connection.QueryAsync<int>(new CommandDefinition(
            sql, new { id = item.Id }, transaction, cancellationToken: cancellationToken))).AsList();

        var known = existing.Count == 0
            ? "it has no criteria yet"
            : $"it has {string.Join(", ", existing.Select(s => $"c{s}"))}";

        var unmet = new List<Unmet>();

        foreach (var criterion in criteria)
        {
            var text = Blank(criterion.Text) ? "…" : Glyph.Flat(criterion.Text);
            var append = $"work_update(ref:\"{item.Ref}\", criteria:[{{text:\"{text}\"}}]) appends it as "
                         + $"c{(existing.Count == 0 ? 1 : existing.Max() + 1)} — the server numbers it";

            if (Blank(criterion.Id))
            {
                if (Blank(criterion.Text))
                {
                    unmet.Add(new Unmet(
                        "a criterion with neither an id nor a text addresses nothing",
                        [append, $"work_update(ref:\"{item.Ref}\", criteria:[{{id:\"c1\", checked:true, "
                                 + "evidence:\"…\"}]) to change one that exists"]));
                }

                continue;
            }

            if (Seq(criterion.Id) is not { } seq || !existing.Contains(seq))
            {
                unmet.Add(new Unmet(
                    $"criterion \"{Glyph.Flat(criterion.Id)}\" does not exist on {item.Ref} — {known}; "
                    + "an id addresses an existing criterion, it never creates one",
                    [
                        append,
                        $"work_get(refs:[\"{item.Ref}\"]) to see the criteria that exist and their ids",
                    ]));
                continue;
            }

            if (criterion.Checked is null && Blank(criterion.Text) && Blank(criterion.Evidence))
            {
                unmet.Add(new Unmet(
                    $"criterion c{seq} is addressed but given nothing to write",
                    $"work_update(ref:\"{item.Ref}\", criteria:[{{id:\"c{seq}\", checked:true, evidence:\"…\"}}])"));
            }
        }

        return unmet.Count == 0
            ? null
            : Refusal.Blocked(
                $"{call}({item.Ref}) — {unmet.Count} criterion row(s) would write nothing. Nothing was written.",
                unmet);
    }

    private static async Task<int> PatchCriteriaAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid itemId,
        IReadOnlyList<CriterionArg> criteria,
        CancellationToken cancellationToken)
    {
        const string update =
            """
            UPDATE item_criterion
               SET checked    = coalesce(@checked, checked),
                   text       = coalesce(@text, text),
                   evidence   = coalesce(@evidence, evidence),
                   checked_at = CASE WHEN coalesce(@checked, checked) THEN coalesce(checked_at, now()) END
             WHERE item_id = @item AND seq = @seq;
            """;

        const string insert =
            """
            INSERT INTO item_criterion (id, item_id, seq, text, checked, evidence, checked_at)
            SELECT @id, @item, coalesce(max(seq), 0) + 1, @text, coalesce(@checked, false), @evidence,
                   CASE WHEN coalesce(@checked, false) THEN now() END
            FROM   item_criterion WHERE item_id = @item;
            """;

        var touched = 0;

        foreach (var criterion in criteria)
        {
            var seq = Seq(criterion.Id);

            if (seq is { } number)
            {
                touched += await connection.ExecuteAsync(new CommandDefinition(
                    update,
                    new
                    {
                        item = itemId,
                        seq = number,
                        @checked = criterion.Checked,
                        text = Blank(criterion.Text) ? null : criterion.Text,
                        evidence = Blank(criterion.Evidence) ? null : criterion.Evidence,
                    },
                    transaction,
                    cancellationToken: cancellationToken));

                continue;
            }

            if (Blank(criterion.Text))
            {
                continue;
            }

            touched += await connection.ExecuteAsync(new CommandDefinition(
                insert,
                new
                {
                    id = Guid.CreateVersion7(),
                    item = itemId,
                    text = criterion.Text,
                    @checked = criterion.Checked,
                    evidence = Blank(criterion.Evidence) ? null : criterion.Evidence,
                },
                transaction,
                cancellationToken: cancellationToken));
        }

        return touched;
    }

    /// <summary><c>c2</c> is criterion seq 2 — the form every refusal and every board row prints.</summary>
    private static int? Seq(string? id)
    {
        if (Blank(id))
        {
            return null;
        }

        var digits = id!.Trim().TrimStart('c', 'C');
        return int.TryParse(digits, out var seq) && seq > 0 ? seq : null;
    }

    private static async Task<decimal> BetweenAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid anchorId,
        Guid? parentId,
        bool before,
        CancellationToken cancellationToken)
    {
        var sql = before
            ? """
              SELECT coalesce(
                (SELECT max(s.seq) FROM item s
                  WHERE s.parent_id IS NOT DISTINCT FROM @parent AND s.seq < a.seq), a.seq - 2) / 2
                + a.seq / 2
              FROM item a WHERE a.id = @anchor;
              """
            : """
              SELECT coalesce(
                (SELECT min(s.seq) FROM item s
                  WHERE s.parent_id IS NOT DISTINCT FROM @parent AND s.seq > a.seq), a.seq + 2) / 2
                + a.seq / 2
              FROM item a WHERE a.id = @anchor;
              """;

        return await connection.ExecuteScalarAsync<decimal>(new CommandDefinition(
            sql,
            new { anchor = anchorId, parent = parentId },
            transaction,
            cancellationToken: cancellationToken));
    }

    private static string[] Fields(UpdateArgs args)
    {
        var fields = new List<string>();
        if (!Blank(args.Title)) fields.Add("title");
        if (!Blank(args.Intent)) fields.Add("intent");
        if (!Blank(args.VerifyCmd)) fields.Add("verify_cmd");
        if (args.VerifyManual is not null) fields.Add("verify_manual");
        if (args.RiskTags is { Length: > 0 }) fields.Add("risk_tags");
        if (args.Priority is not null) fields.Add("priority");
        if (args.Due is not null) fields.Add("due");
        if (args.NotBefore is not null) fields.Add("not_before");
        return [.. fields];
    }

    /// <summary>
    /// doc 07 §1 — a rule whose violation should be impossible lives in Postgres, and its message
    /// already names the fix. Surfacing it beats paraphrasing it in C# and drifting from it.
    /// </summary>
    private static string SiblingRefTaken(string kind, string reference, string? parentRef)
    {
        var holder = parentRef ?? "this workspace";
        var name = parentRef is null ? reference : $"{parentRef}/{reference}";

        return Refusal.Blocked(
            $"work_create(items:[{{kind:\"{kind}\", ref:\"{reference}\"}}]) — {holder} already has a {kind} \"{reference}\".",
            $"a {kind}'s ref is unique among its siblings, ignoring case, or \"{name}\" would name two of them",
            $"work_create(items:[{{kind:\"{kind}\", …}}]) without ref — the server numbers it",
            "work_tree() to see the refs already taken");
    }

    private sealed record Clash(string Kind, string Ref);

    /// <summary>
    /// mcp-fit/1. An item the unique indexes let through whose qualified path would name two items: an item
    /// numbered in a run or project beside a run of that name under it (<c>acme/ga4</c> names both), or a run
    /// named like the self-scoped parent it sits under (<c>neo/neo</c>). Null when none, and for a root.
    /// </summary>
    private static async Task<Clash?> QualifiedClashAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid workspaceId,
        ScopeRefLite? parent,
        Guid? refScopeId,
        bool scopesRefs,
        string reference,
        CancellationToken cancellationToken)
    {
        if (parent is null || refScopeId is not { } scope)
        {
            return null;
        }

        string sql;
        if (!scopesRefs)
        {
            sql =
                """
                SELECT kind AS "Kind", ref AS "Ref" FROM item
                WHERE  workspace_id = @workspace AND lower(ref) = lower(@ref)
                  AND  ref_scope_id = id AND parent_id = @scope
                ORDER  BY seq LIMIT 1;
                """;
        }
        else if (parent.RefScopeId == parent.Id)
        {
            sql =
                """
                SELECT kind AS "Kind", ref AS "Ref" FROM item
                WHERE  workspace_id = @workspace AND lower(ref) = lower(@ref)
                  AND  (id = @scope OR (ref_scope_id = @scope AND id <> @scope))
                ORDER  BY seq LIMIT 1;
                """;
        }
        else
        {
            return null;
        }

        return await connection.QueryFirstOrDefaultAsync<Clash>(new CommandDefinition(
            sql, new { workspace = workspaceId, scope, @ref = reference }, transaction, cancellationToken: cancellationToken));
    }

    private static string QualifiedRefTaken(string kind, string reference, string parentRef, Clash clash, string parentArg, string free)
    {
        var path = $"{parentRef}/{reference}";
        var other = ClashOther(clash, parentRef);

        return Refusal.Blocked(
            $"work_create(items:[{{kind:\"{kind}\", parent:\"{parentArg}\", ref:\"{reference}\"}}]) — \"{path}\" "
            + $"would name both this {kind} and {other}.",
            $"a qualified ref must name one item, or one of the two could only be reached by work_tree; \"{free}\" is free",
            $"work_create(items:[{{kind:\"{kind}\", parent:\"{parentArg}\", ref:\"{free}\", …}}])",
            "work_tree() to see the refs already taken");
    }

    /// <summary>
    /// ops-feedback/6 (doc 16 §6a). pg_trgm's <c>similarity</c> of two titles at or above which <c>work_create</c> names
    /// the open item as possibly the same work. A hint, never a refusal, so it can afford to be generous.
    /// </summary>
    internal const float SimilarTitleThreshold = 0.5f;

    private const int SimilarShown = 3;

    internal sealed record Similar(Guid Id, string Ref, string Title);

    /// <summary>
    /// The open items of one project whose title is similar to <c>@title</c>, most similar first. The title and the project
    /// are values, not a join, so the planner can read <c>item_title_trgm_idx</c> through pg_trgm's <c>%</c>, which compares
    /// against <c>pg_trgm.similarity_threshold</c>; <see cref="SimilarOpenAsync"/> sets it for its transaction only.
    /// </summary>
    public const string SimilarOpenSql =
        """
        SELECT o.id AS "Id", o.ref AS "Ref", o.title AS "Title"
        FROM   item o
        WHERE  o.workspace_id = @workspace
          AND  o.ancestors @> ARRAY[@project]
          AND  o.id <> @id
          AND  o.id <> ALL(@ancestors)
          AND  o.status NOT IN ('done','cancelled','superseded')
          AND  o.title % @title
          AND  similarity(o.title, @title) >= @threshold
        ORDER  BY similarity(o.title, @title) DESC, o.seq, o.id
        LIMIT  @limit;
        """;

    private sealed class SimilarTo
    {
        public string Title { get; init; } = "";
        public Guid WorkspaceId { get; init; }
        public Guid[] Ancestors { get; init; } = [];
        public Guid? Project { get; init; }
    }

    /// <summary>
    /// Up to <see cref="SimilarShown"/> open items in the new item's project whose title is similar to its own, most
    /// similar first; none for an item under no project. Its own ancestors are left out: a task titled like its run is
    /// the run's work, not a second copy of it.
    /// </summary>
    private static async Task<IReadOnlyList<Similar>> SimilarOpenAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        const string item =
            """
            SELECT n.title AS "Title", n.workspace_id AS "WorkspaceId", n.ancestors AS "Ancestors",
                   (SELECT a.id FROM item a
                    WHERE  a.kind = 'project' AND a.id = ANY(n.ancestors)
                    ORDER  BY array_position(n.ancestors, a.id) DESC
                    LIMIT  1) AS "Project"
            FROM   item n
            WHERE  n.id = @id
              AND  set_config('pg_trgm.similarity_threshold', @threshold, true) IS NOT NULL;
            """;

        var to = await connection.QuerySingleAsync<SimilarTo>(new CommandDefinition(
            item,
            new { id = itemId, threshold = SimilarTitleThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            transaction,
            cancellationToken: cancellationToken));

        if (to.Project is not { } project)
        {
            return [];
        }

        return (await connection.QueryAsync<Similar>(new CommandDefinition(
            SimilarOpenSql,
            new
            {
                id = itemId,
                workspace = to.WorkspaceId,
                project,
                ancestors = to.Ancestors,
                title = to.Title,
                threshold = SimilarTitleThreshold,
                limit = SimilarShown,
            },
            transaction,
            cancellationToken: cancellationToken))).AsList();
    }

    /// <summary>The columns a similar-item line fits in, the result's four-space indent included.</summary>
    private const int SimilarWidth = 100;

    /// <summary>One similar item, indented under the created row; <c>CreateAsync</c> adds as much title as fits.</summary>
    private static string SimilarHead(string reference) => $"          similar, open: work_get(refs:[\"{reference}\"])";

    private static string ClashOther(Clash clash, string parentRef)
        => clash.Ref.Equals(parentRef, StringComparison.OrdinalIgnoreCase)
            ? $"the {clash.Kind} {parentRef} itself"
            : $"the {clash.Kind} {clash.Ref}";

    private sealed record SubtreeClash(Guid Id, string Ref, string Kind, Guid OtherId, string OtherRef, string OtherKind, string Holder);

    /// <summary>
    /// ops-feedback/6. <see cref="QualifiedClashAsync"/>'s two shapes for every item at or under <paramref name="itemId"/>,
    /// as the rows stand now: an item numbered in a scope beside a self-scoped child of that scope with its name, and a
    /// self-scoped item named like its self-scoped parent or like an item numbered in that parent. <c>Holder</c> is the
    /// ref the colliding path starts with. A move reads it before and after, and refuses only what the move added.
    /// </summary>
    private static async Task<IReadOnlyList<SubtreeClash>> SubtreeClashesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT a.id AS "Id", a.ref AS "Ref", a.kind AS "Kind",
                   b.id AS "OtherId", b.ref AS "OtherRef", b.kind AS "OtherKind", h.ref AS "Holder"
            FROM   item a
            JOIN   item h ON h.id = CASE WHEN a.ref_scope_id = a.id THEN a.parent_id ELSE a.ref_scope_id END
            JOIN   item b ON b.workspace_id = a.workspace_id AND lower(b.ref) = lower(a.ref) AND b.id <> a.id
            WHERE  (a.id = @item OR a.ancestors @> ARRAY[@item]::uuid[])
              AND  (   (a.ref_scope_id <> a.id
                        AND b.ref_scope_id = b.id AND b.parent_id = a.ref_scope_id)
                    OR (a.ref_scope_id = a.id AND h.ref_scope_id = h.id
                        AND (b.id = h.id OR (b.ref_scope_id = h.id AND b.id <> h.id))))
            ORDER  BY array_length(a.ancestors, 1), a.seq, b.seq;
            """;

        return (await connection.QueryAsync<SubtreeClash>(new CommandDefinition(
            sql, new { item = itemId }, transaction, cancellationToken: cancellationToken))).AsList();
    }

    private static string MoveRefTaken(string call, string asked, ItemRow item, SubtreeClash clash)
    {
        var path = $"{clash.Holder}/{clash.Ref}";
        var named = clash.Id == item.Id ? $"this {item.Kind}" : $"the {clash.Kind} {clash.Ref} under it";
        var other = ClashOther(new Clash(clash.OtherKind, clash.OtherRef), clash.Holder);

        return Refusal.Blocked(
            $"{call} — \"{path}\" would name both {named} and {other}.",
            "a qualified ref must name one item, or one of the two could only be reached by work_tree; nothing was moved",
            $"work_move(ref:\"{asked}\", parent:\"<a parent where {clash.Ref} names one item>\")",
            "work_tree() to see the refs already taken");
    }

    private static string FromPostgres(PostgresException refused, string call)
    {
        var routes = new List<string>();
        if (!Blank(refused.Hint))
        {
            routes.Add(refused.Hint!);
        }

        routes.Add("work_tree() to see the shape this has to fit");

        return Refusal.Blocked(
            $"{call} — the schema refused it.",
            Glyph.Flat(refused.MessageText),
            [.. routes]);
    }

    /// <summary>
    /// The transport's last line (doc 04 §3). A guard no writer path catches itself — in practice a
    /// concurrent write taking a ref, seq or claim between this call's check and its insert — still
    /// comes back as a refusal with a route, never as "An error occurred".
    /// </summary>
    public static string Uncaught(PostgresException refused, string call)
    {
        var routes = new List<string>
        {
            $"{call} again — a concurrent write can take a ref, a seq or a claim between this call's "
            + "check and its insert, and the retry reads the new state",
        };

        if (!Blank(refused.Hint))
        {
            routes.Add(refused.Hint!);
        }

        routes.Add("work_brief() to see the state as it stands now");

        return Refusal.Blocked(
            $"{call} — the schema refused it.",
            Glyph.Flat(refused.MessageText),
            [.. routes]);
    }
}
