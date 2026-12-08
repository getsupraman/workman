using Dapper;
using Microsoft.EntityFrameworkCore;
using Workman.Core.Board;
using Workman.Core.Domain;
using Workman.Core.Queries;
using Workman.Core.Rendering;
using Workman.Core.Writing;
using Workman.Tests.Store;
using Xunit;
using static Workman.Tests.Store.Tokens;

namespace Workman.Tests.Write;

/// <summary>
/// ops-feedback/6 (doc 16 §6). One reality is one record and one ref one item, on every path that names an item:
/// <c>work_create</c> names the open items whose titles are like the new one's, <c>work_import</c> and
/// <c>work_move</c> refuse the qualified-name collision <c>work_create</c> refuses, the <c>web</c> link resolves to its
/// item alone, and attention prints the blocker target and the due-soon blockers by a ref that resolves. The live
/// case: a followup <c>ref-guard-other-paths</c> in two runs of one project.
/// </summary>
[Collection(StoreCollection.Name)]
public sealed class IdentityPathsTests(PostgresFixture fixture)
{
    private const string Twin = "ref-guard-other-paths";

    // --- (a) the similar-title hint ---

    [Fact]
    public async Task Work_create_names_an_open_item_with_a_similar_title_by_a_ref_that_resolves_and_still_creates()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var project = await ProjectRefAsync(world);
        await CreateAsync(world, new NewItemArg("followup", "Grant GA4 read access", Ref: "ga4-grant", Parent: project));

        var created = await world.Writer.CreateAsync(world.WorkspaceId, WriteSeed.Orchestrator,
            [new NewItemArg("followup", "Grant GA4 read access to the reader", Ref: "ga4-reader", Parent: project)], Ct);

        Assert.False(created.Refused, created.Text);
        var hint = Assert.Single(HintLines(created.Text));
        Assert.Equal("              similar, open: work_get(refs:[\"ga4-grant\"])  Grant GA4 read access", hint);
        Assert.Equal(await IdAsync(world, "ga4-grant"), await ResolvesToAsync(world, "ga4-grant"));
        Assert.Equal(1, await CountAsync(world, "ga4-reader"));
    }

    [Fact]
    public async Task Work_create_adds_nothing_when_no_open_item_is_similar_closed_ones_and_its_own_parent_included()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var project = await ProjectRefAsync(world);
        var closed = await WriteSeed.ChildAsync(world, world.ProjectId, "old-grant", kind: "followup", status: ItemStatus.Done);
        await RetitleAsync(world, closed, "Grant GA4 read access");
        await RetitleAsync(world, world.RunId, "Grant GA4 read access");

        var dissimilar = await world.Writer.CreateAsync(world.WorkspaceId, WriteSeed.Orchestrator,
            [new NewItemArg("followup", "Rotate the signing keys", Ref: "rotate-keys", Parent: project)], Ct);
        var underItsRun = await world.Writer.CreateAsync(world.WorkspaceId, WriteSeed.Orchestrator,
            [new NewItemArg("followup", "Grant GA4 read access", Parent: "run-a")], Ct);

        foreach (var result in new[] { dissimilar, underItsRun })
        {
            Assert.False(result.Refused, result.Text);
            Assert.DoesNotContain("similar", result.Text, StringComparison.Ordinal);
            Assert.Equal(4, result.Text.Split('\n').Length);
        }
    }

    [Fact]
    public async Task A_project_is_under_no_project_and_gets_no_hint()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await RetitleAsync(world, world.ProjectId, "Acme analytics platform");

        var created = await world.Writer.CreateAsync(world.WorkspaceId, WriteSeed.Orchestrator,
            [new NewItemArg("project", "Acme analytics platform", Ref: $"acme-{Guid.CreateVersion7():n}"[..14])], Ct);

        Assert.False(created.Refused, created.Text);
        Assert.Empty(HintLines(created.Text));
    }

    /// <summary>
    /// A project of a few thousand open items, every title unlike the new one: the match reads item_title_trgm_idx
    /// rather than computing similarity for each of them.
    /// </summary>
    [Fact]
    public async Task The_similar_title_match_reads_the_title_trigram_index_in_a_large_project()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var template = await WriteSeed.ChildAsync(world, world.ProjectId, "bulk-template", kind: "followup");

        await using var connection = await fixture.DataSource.OpenConnectionAsync(Ct);
        await connection.ExecuteAsync(
            $$"""
            DO $bulk$
            DECLARE cols text;
            BEGIN
                -- the rows copy a seeded item whole, ancestors included, so its triggers have nothing left to derive
                PERFORM set_config('session_replication_role', 'replica', true);
                SELECT string_agg(quote_ident(column_name), ', ') INTO cols
                FROM   information_schema.columns
                WHERE  table_name = 'item' AND is_generated = 'NEVER'
                  AND  column_name NOT IN ('id', 'ref', 'seq', 'title');
                EXECUTE format(
                    'INSERT INTO item (id, ref, seq, title, %1$s)
                     SELECT gen_random_uuid(), ''bulk-'' || g, 100 + g, md5(g::text), %1$s
                     FROM item, generate_series(1, 20000) g WHERE item.id = %2$L', cols, '{{template}}');
            END $bulk$;
            ANALYZE item;
            """);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await connection.ExecuteAsync("SELECT set_config('pg_trgm.similarity_threshold', '0.5', true);", transaction: transaction);

        var plan = string.Join('\n', await connection.QueryAsync<string>("EXPLAIN " + WorkWriter.SimilarOpenSql,
            new
            {
                id = Guid.NewGuid(), workspace = world.WorkspaceId, project = world.ProjectId, ancestors = new[] { world.ProjectId },
                title = "Grant GA4 read access", threshold = 0.5f, limit = 3,
            },
            transaction));

        Assert.True(plan.Contains("item_title_trgm_idx", StringComparison.Ordinal), plan);
    }

    /// <summary>The live case: the similar item's bare ref names two items, so the hint prints the form that names one.</summary>
    [Fact]
    public async Task A_batch_gets_one_hint_per_matching_item_within_100_columns_each_ref_resolving_to_one_item()
    {
        var world = await TwinsAsync();
        var project = await ProjectRefAsync(world);

        var created = await world.Writer.CreateAsync(world.WorkspaceId, WriteSeed.Orchestrator,
        [
            new NewItemArg("followup", "Guard the qualified ref on every other naming path", Ref: "guard-paths", Parent: project),
            new NewItemArg("followup", "Rotate the signing keys", Ref: "rotate-keys", Parent: project),
            new NewItemArg("followup", "Guard qualified refs on the other naming paths", Ref: "guard-paths-2", Parent: project),
        ], Ct);

        Assert.False(created.Refused, created.Text);
        Assert.All(HintLines(created.Text), l => Assert.True(l.Length <= 100, l));

        var lines = created.Text.Split('\n');
        var rotate = Array.FindIndex(lines, l => l.Contains("rotate-keys", StringComparison.Ordinal));
        Assert.DoesNotContain("similar", lines[rotate + 1], StringComparison.Ordinal);

        var hints = HintLines(created.Text);
        Assert.InRange(hints.Count, 3, 6);
        Assert.True(hints.Count(h => h.Contains("guard-paths\"", StringComparison.Ordinal)) == 1, created.Text);

        var twins = new HashSet<Guid>();
        foreach (var form in hints.Select(h => h.Split('"')[1]))
        {
            var id = await ResolvesToAsync(world, form);
            if (form.EndsWith(Twin, StringComparison.Ordinal))
            {
                twins.Add(id);
            }
        }

        Assert.Equal(2, twins.Count);
    }

    // --- (b) the qualified-name guard on import and move ---

    [Fact]
    public async Task Work_import_refuses_a_ref_whose_qualified_path_names_a_run_and_names_the_free_ref()
    {
        var world = await BoundAsync();
        var project = await ProjectRefAsync(world);
        await CreateAsync(world, new NewItemArg("run", "GA4 access", Ref: "ga4-access", Parent: project));

        var refused = await ImportAsync(world, project,
            new ImportItemArg(new("docs/plan.md", "## GA4"), "followup", "still open", "Grant GA4 read access", Ref: "ga4-access"));

        Assert.True(refused.Refused, refused.Text);
        RefusalShape.SelfCorrecting(refused.Text);
        Assert.Contains($"\"{project}/ga4-access\" would name both this followup and the run ga4-access", refused.Text, StringComparison.Ordinal);
        Assert.Contains("with that row's ref:\"ga4-access-2\"", refused.Text, StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync(world, "ga4-access"));

        var free = await ImportAsync(world, project,
            new ImportItemArg(new("docs/plan.md", "## GA4"), "followup", "still open", "Grant GA4 read access", Ref: "ga4-access-2"));
        Assert.False(free.Refused, free.Text);
        Assert.Equal(await IdAsync(world, "ga4-access-2"), await ResolvesToAsync(world, $"{project}/ga4-access-2"));
    }

    [Fact]
    public async Task Work_import_refuses_a_run_named_like_a_project_level_item_or_its_project()
    {
        var world = await BoundAsync();
        var project = await ProjectRefAsync(world);
        await CreateAsync(world, new NewItemArg("followup", "Map the domain", Ref: "domain-map", Parent: project));

        var beside = await ImportAsync(world, project,
            new ImportItemArg(new("docs/plan.md", "## Map"), "run", "still open", "Domain map", Ref: "domain-map"));
        var itself = await ImportAsync(world, project,
            new ImportItemArg(new("docs/plan.md", "## Self"), "run", "still open", "Itself", Ref: project));

        Assert.True(beside.Refused, beside.Text);
        Assert.Contains("would name both this run and the followup domain-map", beside.Text, StringComparison.Ordinal);
        Assert.True(itself.Refused, itself.Text);
        Assert.Contains($"would name both this run and the project {project} itself", itself.Text, StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync(world, "domain-map"));
    }

    [Fact]
    public async Task Work_move_refuses_a_move_that_makes_a_qualified_path_name_two_items_and_moves_nothing()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.SecondRunAsync(world);
        var project = await ProjectRefAsync(world);
        await CreateAsync(world, new NewItemArg("run", "GA4 access", Ref: "ga4-access", Parent: project));
        var followup = await WriteSeed.ChildAsync(world, world.RunId, "ga4-access", kind: "followup");

        var refused = await world.Writer.MoveAsync(world.WorkspaceId, WriteSeed.Orchestrator, "run-a/ga4-access", project, null, null, Ct);

        Assert.True(refused.Refused, refused.Text);
        RefusalShape.SelfCorrecting(refused.Text);
        Assert.Contains($"work_move(ref:\"run-a/ga4-access\", parent:\"{project}\") — \"{project}/ga4-access\" would name both "
                        + "this followup and the run ga4-access", refused.Text, StringComparison.Ordinal);
        Assert.Contains("work_move(ref:\"run-a/ga4-access\", parent:\"<a parent where", refused.Text, StringComparison.Ordinal);
        Assert.Equal(world.RunId, await ParentAsync(followup));

        var moved = await world.Writer.MoveAsync(world.WorkspaceId, WriteSeed.Orchestrator, "run-a/ga4-access", "run-b", null, null, Ct);
        Assert.False(moved.Refused, moved.Text);
        Assert.Equal(followup, await ResolvesToAsync(world, "run-b/ga4-access"));
    }

    [Fact]
    public async Task Work_move_refuses_a_run_moved_beside_a_project_level_item_of_its_name()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var other = $"o{Guid.CreateVersion7():n}"[..10];
        await CreateAsync(world, new NewItemArg("project", "The other project", Ref: other));
        await CreateAsync(world, new NewItemArg("followup", "Run A's name, taken", Ref: "run-a", Parent: other));

        var refused = await world.Writer.MoveAsync(world.WorkspaceId, WriteSeed.Orchestrator, "run-a/run-a", other, null, null, Ct);

        Assert.True(refused.Refused, refused.Text);
        Assert.Contains($"\"{other}/run-a\" would name both this run and the followup run-a", refused.Text, StringComparison.Ordinal);
        Assert.Equal(world.ProjectId, await ParentAsync(world.RunId));
    }

    [Fact]
    public async Task A_move_that_keeps_an_existing_collision_is_not_refused_for_it()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var project = await ProjectRefAsync(world);
        var followup = await WriteSeed.ChildAsync(world, world.ProjectId, "run-a", kind: "followup");
        var feature = await WriteSeed.ChildAsync(world, world.ProjectId, "billing", kind: "feature");

        // Seeded as data written before the guard: project/run-a names the run and this followup alike.
        var moved = await world.Writer.MoveAsync(
            world.WorkspaceId, WriteSeed.Orchestrator, $"{project}/{project}/run-a", "billing", null, null, Ct);

        Assert.False(moved.Refused, moved.Text);
        Assert.Equal(feature, await ParentAsync(followup));
    }

    // --- (c) /r links resolve to one item ---

    [Fact]
    public async Task Every_web_line_resolves_to_its_item_alone_and_a_typed_ambiguous_path_still_offers_the_candidates()
    {
        var world = await TwinsAsync();
        var project = await ProjectRefAsync(world);
        var beside = await WriteSeed.ChildAsync(world, world.ProjectId, "run-b", kind: "followup");
        var board = new BoardQueries(fixture.DataSource);

        // Before: the project-level followup and the run share the full ref project/run-b.
        Assert.Equal(2, (await board.ResolveAsync(world.WorkspaceId, (await board.FullRefAsync(beside, Ct))!, Ct)).Count);

        List<Guid> ids;
        await using (var connection = await fixture.DataSource.OpenConnectionAsync(Ct))
        {
            ids = [.. await connection.QueryAsync<Guid>("SELECT id FROM item WHERE workspace_id = @ws;", new { ws = world.WorkspaceId })];
        }

        var reader = world.Reader;
        var home = await world.ScopeAsync(project);
        foreach (var id in ids)
        {
            var link = await board.LinkRefAsync(world.WorkspaceId, id, Ct);
            Assert.Equal(id, await ResolvesToAsync(world, link!));

            var item = (await board.ResolveAsync(world.WorkspaceId, link!, Ct)).Single();
            var form = await board.UniqueRefAsync(world.WorkspaceId, item, Ct);
            var got = await reader.GetAsync(home, [form!], [], Ct, webBase: "https://x.example");
            var web = Assert.Single(got.Split('\n'), l => l.StartsWith("  web       ", StringComparison.Ordinal));
            var path = string.Join('/', web.Split("/r/")[1].Split('/').Select(Uri.UnescapeDataString));
            Assert.Equal(id, await ResolvesToAsync(world, path));
        }

        // The v1 API's batch (the inbox's and the calendar feed's links) lands on the same items.
        var rows = await new ApiQueries(fixture.DataSource).RefsAsync(ids, Ct);
        var batch = await board.RefFormsAsync([.. rows.Select(r => (r.Scope, r.RefShared, (string?)r.FullRef))], Ct);
        foreach (var row in rows)
        {
            var link = batch[row.Id].Link!;
            var hits = await board.ResolveAsync(world.WorkspaceId, link, Ct);
            Assert.True(hits is [var hit] && hit.Id == row.Id, $"{row.Kind} {row.Ref}: {link} resolves to {hits.Count}");
        }

        var typed = Assert.IsType<ScopeResult.Ambiguous>(await reader.ResolveAsync(world.Slug, $"{project}/run-b", Ct));
        Assert.Equal(2, typed.Candidates.Count);
        Assert.IsType<ScopeResult.Ambiguous>(await reader.ResolveAsync(world.Slug, Twin, Ct));
    }

    // --- (d) attention prints refs that resolve ---

    [Fact]
    public async Task Attention_qualifies_an_ambiguous_blocker_target_outside_the_readers_run_and_keeps_a_unique_one_bare()
    {
        var world = await TwinsAsync();
        var project = await ProjectRefAsync(world);
        var target = await IdAsync(world, Twin, "run-b");
        await WriteSeed.ChildAsync(world, target, "F-01", kind: "finding", severity: "blocker");
        await WriteSeed.ChildAsync(world, world.TaskId, "F-02", kind: "finding", severity: "blocker");

        var lines = await world.Reader.AttentionAsync(await world.ScopeAsync(project), Ct);

        var ambiguous = Assert.Single(lines, l => l.What.StartsWith("run-b/F-01", StringComparison.Ordinal));
        Assert.Contains($" against run-b/{Twin}: ", ambiguous.What, StringComparison.Ordinal);
        Assert.Equal(target, await ResolvesToAsync(world, $"run-b/{Twin}"));

        var unique = Assert.Single(lines, l => l.What.StartsWith("run-a/F-02", StringComparison.Ordinal));
        Assert.Contains(" against run-a/1.1: ", unique.What, StringComparison.Ordinal);

        var inside = await world.Reader.AttentionAsync(await world.ScopeAsync("run-a"), Ct);
        Assert.Contains(inside, l => l.What.StartsWith("F-02 (BLOCKER) is open against 1.1: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Attention_names_an_ambiguous_due_soon_blocker_by_a_ref_that_resolves_and_its_call_too()
    {
        var world = await TwinsAsync();
        var project = await ProjectRefAsync(world);
        var blocker = await IdAsync(world, Twin, "run-b");
        var local = await WriteSeed.ChildAsync(world, world.PhaseId, "1.3");
        await ExecAsync("UPDATE item SET seq = 99 WHERE id = @id;", new { id = local });
        await ExecAsync("UPDATE item SET due_on = '2026-11-22' WHERE id = @id;", new { id = world.TaskId });
        await WriteSeed.LinkAsync(world, blocker, world.TaskId, LinkType.Blocks);
        await WriteSeed.LinkAsync(world, local, world.TaskId, LinkType.Blocks);

        var reader = new BoardReader(
            new WorkmanQueries(fixture.DataSource), new BoardQueries(fixture.DataSource),
            new FixedClock(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero)));

        var above = Assert.Single(await reader.AttentionAsync(await world.ScopeAsync(project), Ct), l => l.Rank == AttentionRank.DueSoonBlocked);
        Assert.EndsWith($"still blocked by run-b/{Twin}, run-a/1.3", above.What, StringComparison.Ordinal);
        Assert.Equal($"work_get(refs:[\"run-b/{Twin}\"]) to unblock it", above.Call);
        Assert.Equal(blocker, await ResolvesToAsync(world, $"run-b/{Twin}"));

        var inside = Assert.Single(await reader.AttentionAsync(await world.ScopeAsync("run-a"), Ct), l => l.Rank == AttentionRank.DueSoonBlocked);
        Assert.EndsWith($"still blocked by run-b/{Twin}, 1.3", inside.What, StringComparison.Ordinal);
    }

    // --- helpers ---

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>The seeded world with a second run, and a followup <see cref="Twin"/> in each run.</summary>
    private async Task<WriteWorld> TwinsAsync()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.SecondRunAsync(world);
        foreach (var run in new[] { "run-a", "run-b" })
        {
            var id = await WriteSeed.ChildAsync(world, (await world.ItemAsync(run)).Id, Twin, kind: "followup");
            await RetitleAsync(world, id, "Guard the qualified ref on the other naming paths");
        }

        return world;
    }

    private async Task<WriteWorld> BoundAsync()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var bound = await world.Writer.UpdateAsync(
            world.WorkspaceId, WriteSeed.Orchestrator, await ProjectRefAsync(world),
            new UpdateArgs(Repo: new RepoArg($"git@github.com:acme/identity-{world.WorkspaceId:n}.git")), Ct);
        Assert.False(bound.Refused, bound.Text);
        return world;
    }

    private static Task<WriteResult> ImportAsync(WriteWorld world, string project, ImportItemArg item)
        => world.Writer.ImportAsync(world.WorkspaceId, WriteSeed.Orchestrator, project, [item], false, Ct);

    private static List<string> HintLines(string text)
        => [.. text.Split('\n').Where(l => l.Contains("similar, open:", StringComparison.Ordinal))];

    private static async Task CreateAsync(WriteWorld world, NewItemArg item)
    {
        var created = await world.Writer.CreateAsync(world.WorkspaceId, WriteSeed.Orchestrator, [item], Ct);
        Assert.False(created.Refused, created.Text);
    }

    private async Task<Guid> ResolvesToAsync(WriteWorld world, string reference)
        => Assert.Single(await new BoardQueries(fixture.DataSource).ResolveAsync(world.WorkspaceId, reference, Ct)).Id;

    private async Task<Guid> IdAsync(WriteWorld world, string reference, string? run = null)
    {
        await using var db = fixture.NewContext();
        var rows = await db.Items.Where(i => i.WorkspaceId == world.WorkspaceId && i.Ref == reference).ToListAsync(Ct);
        if (run is null)
        {
            return Assert.Single(rows).Id;
        }

        var runId = (await world.ItemAsync(run)).Id;
        return rows.Single(r => r.ParentId == runId).Id;
    }

    private async Task<Guid?> ParentAsync(Guid id)
    {
        await using var db = fixture.NewContext();
        return (await db.Items.SingleAsync(i => i.Id == id, Ct)).ParentId;
    }

    private async Task<int> CountAsync(WriteWorld world, string reference)
    {
        await using var db = fixture.NewContext();
        return await db.Items.CountAsync(i => i.WorkspaceId == world.WorkspaceId && i.Ref == reference, Ct);
    }

    private Task RetitleAsync(WriteWorld world, Guid id, string title)
        => ExecAsync("UPDATE item SET title = @title WHERE id = @id;", new { id, title });

    private async Task ExecAsync(string sql, object parameters)
    {
        await using var connection = await fixture.DataSource.OpenConnectionAsync(Ct);
        await connection.ExecuteAsync(sql, parameters);
    }

    private static async Task<string> ProjectRefAsync(WriteWorld world)
    {
        await using var db = world.Fixture.NewContext();
        return (await db.Items.SingleAsync(i => i.Id == world.ProjectId, Ct)).Ref;
    }
}
