using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Workman.Core.Domain;
using Workman.Core.Migrations;
using Workman.Core.Queries;
using Workman.Core.Writing;
using Workman.Tests.App;
using Workman.Tests.App.V1;
using Workman.Tests.Read;
using Workman.Tests.Store;
using Xunit;
using static Workman.Tests.Store.Tokens;

namespace Workman.Tests.Write;

/// <summary>
/// ops-feedback/3 (doc 16 §3) — typed evidence. A verification carries a basis: <c>planned</c>, <c>substitute</c>,
/// <c>confirmed</c> or <c>inherited</c>. Substitute and inherited evidence is an orchestrator's or a controller's, always
/// carries a reason, closes through both <c>work_verify</c> and the one-call close, never rewrites <c>verify_cmd</c>, and
/// is shown and counted as what it is — never as a planned pass.
/// </summary>
[Collection(StoreCollection.Name)]
public sealed class EvidenceBasisTests(PostgresFixture fixture)
{
    private const string Planned = "dotnet test --filter Guard";
    private const string Instead = "dotnet build -warnaserror";
    private const string Printed = "Build succeeded. 0 Warning(s) 0 Error(s)";
    private const string Why = "the Guard filter matches no test since the rename";
    private const string Lent = "the merge commit carries this fix; its suite covers it";

    private static readonly Actor Controller = new("controller-a", ActorRole.Controller);
    private static readonly Actor Person = new("a-person", ActorRole.Human);

    // ── substitute ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Substitute_closes_on_both_write_paths_and_leaves_verify_cmd_as_planned(bool bundled)
    {
        var world = await WorldAsync();

        var closed = bundled
            ? await Close(world, "1.1", Substituted())
            : await CloseAfter(world, await Substitute(world, WriteSeed.Orchestrator));

        Assert.False(closed.Refused, closed.Text);
        Assert.DoesNotContain("FORCED", closed.Text, StringComparison.Ordinal);
        Assert.Equal(ItemStatus.Done, await world.StatusAsync("1.1"));
        Assert.Equal(Planned, (await world.ItemAsync("1.1")).VerifyCmd);
        Assert.DoesNotContain("forced_transition", await WriteSeed.EventKindsAsync(world, world.TaskId));

        var row = Assert.Single(await RowsAsync(world, world.TaskId));
        Assert.Equal(("substitute", Instead, Why, true, "orchestrator", (Guid?)null), row);
    }

    [Fact]
    public async Task Substitute_from_a_controller_closes_too()
    {
        var world = await WorldAsync();

        var recorded = await Substitute(world, Controller);
        Assert.False(recorded.Refused, recorded.Text);
        Assert.False((await Close(world, "1.1", new StatusArgs(Commit: "a1b2c3d"))).Refused);
    }

    [Theory]
    [InlineData("substitute")]
    [InlineData("inherited")]
    public async Task A_worker_cannot_record_substitute_or_inherited_evidence_and_is_given_the_report_route(string basis)
    {
        var world = await WorldAsync();
        await SourceAsync(world, "1.2");
        var before = await TraceAsync(world);

        var refused = basis == "substitute"
            ? await Substitute(world, WriteSeed.Worker)
            : await Inherit(world, WriteSeed.Worker);

        Assert.True(refused.Refused, refused.Text);
        RefusalShape.SelfCorrecting(refused.Text);
        Assert.Contains($"a worker cannot record {basis} evidence", refused.Text, StringComparison.Ordinal);
        Assert.Contains("work_report(ref:\"1.1\"", refused.Text, StringComparison.Ordinal);

        var bundled = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", "done", WriteSeed.Worker,
            basis == "substitute" ? Substituted() : Inherited(), Ct);
        Assert.True(bundled.Refused, bundled.Text);

        Assert.Equal(before, await TraceAsync(world));
    }

    [Theory]
    [InlineData("substitute")]
    [InlineData("inherited")]
    public async Task A_person_at_the_dashboard_cannot_record_substitute_or_inherited_evidence(string basis)
    {
        var world = await WorldAsync();
        await SourceAsync(world, "1.2");
        var before = await TraceAsync(world);

        var refused = basis == "substitute" ? await Substitute(world, Person) : await Inherit(world, Person);
        var bundled = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", "done", Person, basis == "substitute" ? Substituted() : Inherited(), Ct);

        Assert.True(refused.Refused, refused.Text);
        Assert.Contains($"a human cannot record {basis} evidence", refused.Text, StringComparison.Ordinal);
        Assert.True(bundled.Refused, bundled.Text);
        Assert.Contains($"a human cannot record {basis} evidence", bundled.Text, StringComparison.Ordinal);
        Assert.Equal(before, await TraceAsync(world));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task Substitute_without_a_reason_is_refused_on_both_paths(string? reason)
    {
        var world = await WorldAsync();
        var before = await TraceAsync(world);

        var refused = await Substitute(world, WriteSeed.Orchestrator, reason);
        var bundled = await Close(world, "1.1", Substituted(reason));

        Assert.True(refused.Refused, refused.Text);
        RefusalShape.SelfCorrecting(refused.Text);
        Assert.Contains("reason is missing", refused.Text, StringComparison.Ordinal);
        Assert.True(bundled.Refused, bundled.Text);
        Assert.Contains("reason is missing", bundled.Text, StringComparison.Ordinal);
        Assert.Equal(before, await TraceAsync(world));
    }

    [Fact]
    public async Task Substitute_in_the_one_call_close_needs_its_command_and_a_green_run()
    {
        var world = await WorldAsync();
        var before = await TraceAsync(world);

        var commandless = await Close(world, "1.1", new StatusArgs(
            Commit: "a1b2c3d",
            Verify: new VerifyArg(ResultLine: Printed, Passed: true, Basis: "substitute", Reason: Why)));
        Assert.True(commandless.Refused, commandless.Text);
        Assert.Contains("command is missing", commandless.Text, StringComparison.Ordinal);

        var red = await Close(world, "1.1", new StatusArgs(
            Commit: "a1b2c3d",
            Verify: new VerifyArg(Command: Instead, ResultLine: "Build FAILED.", Passed: false, Basis: "substitute", Reason: Why)));
        Assert.True(red.Refused, red.Text);
        Assert.Contains("did not pass", red.Text, StringComparison.Ordinal);

        Assert.Equal(before, await TraceAsync(world));
    }

    /// <summary>The 3.3.0 rule stands for planned evidence: another command in the one-call close refuses.</summary>
    [Fact]
    public async Task Planned_evidence_with_another_command_in_the_one_call_close_still_refuses()
    {
        var world = await WorldAsync();

        var refused = await Close(world, "1.1", new StatusArgs(
            Commit: "a1b2c3d", Verify: new VerifyArg(Command: Instead, ResultLine: Printed, Passed: true)));

        Assert.True(refused.Refused, refused.Text);
        Assert.Contains($"not this item's verify_cmd \"{Planned}\"", refused.Text, StringComparison.Ordinal);
        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.1"));
    }

    [Theory]
    [InlineData("borrowed", null, null)]
    [InlineData(null, Why, null)]
    [InlineData(null, null, "1.2")]
    public async Task A_basis_nobody_named_or_a_reason_or_source_on_planned_evidence_is_refused(string? basis, string? reason, string? by)
    {
        var world = await WorldAsync();
        var before = await TraceAsync(world);

        var refused = await world.Writer.VerifyAsync(
            world.WorkspaceId, "1.1", WriteSeed.Orchestrator, Planned, "Passed! 3/3", true, null, null, null, Ct,
            basis, reason, by);

        Assert.True(refused.Refused, refused.Text);
        RefusalShape.SelfCorrecting(refused.Text);
        Assert.Equal(before, await TraceAsync(world));
    }

    // ── inherited ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inherited_closes_on_both_write_paths_and_leaves_verify_cmd_as_planned(bool bundled)
    {
        var world = await WorldAsync();
        var source = await SourceAsync(world, "1.2");

        var closed = bundled
            ? await Close(world, "1.1", Inherited())
            : await CloseAfter(world, await Inherit(world, WriteSeed.Orchestrator));

        Assert.False(closed.Refused, closed.Text);
        Assert.Equal(ItemStatus.Done, await world.StatusAsync("1.1"));
        Assert.Equal(Planned, (await world.ItemAsync("1.1")).VerifyCmd);

        var row = Assert.Single(await RowsAsync(world, world.TaskId));
        Assert.Equal(("inherited", (string?)null, Lent, true, "orchestrator", (Guid?)source), row);
    }

    [Theory]
    [InlineData(null, "1.2", "reason is missing")]
    [InlineData(Lent, null, "by is missing")]
    public async Task Inherited_without_its_reason_or_its_source_is_refused_on_both_paths(string? reason, string? by, string problem)
    {
        var world = await WorldAsync();
        await SourceAsync(world, "1.2");
        var before = await TraceAsync(world);

        var refused = await Inherit(world, WriteSeed.Orchestrator, reason, by);
        var bundled = await Close(world, "1.1", Inherited(reason, by));

        Assert.True(refused.Refused, refused.Text);
        Assert.Contains(problem, refused.Text, StringComparison.Ordinal);
        Assert.True(bundled.Refused, bundled.Text);
        Assert.Contains(problem, bundled.Text, StringComparison.Ordinal);
        Assert.Equal(before, await TraceAsync(world));
    }

    [Fact]
    public async Task Inherited_from_an_item_that_is_not_done_is_refused()
    {
        var world = await WorldAsync();
        await SourceAsync(world, "1.2", ItemStatus.InProgress);
        var before = await TraceAsync(world);

        var refused = await Inherit(world, WriteSeed.Orchestrator);
        var bundled = await Close(world, "1.1", Inherited());

        Assert.True(refused.Refused, refused.Text);
        RefusalShape.SelfCorrecting(refused.Text);
        Assert.Contains("1.2 is in_progress, not done", refused.Text, StringComparison.Ordinal);
        Assert.True(bundled.Refused, bundled.Text);
        Assert.Equal(before, await TraceAsync(world));
    }

    [Fact]
    public async Task Inherited_from_an_item_without_a_passed_verification_of_its_own_is_refused()
    {
        var world = await WorldAsync();
        var source = await WriteSeed.ChildAsync(world, world.PhaseId, "1.2", status: ItemStatus.Done);
        await WriteSeed.VerificationAsync(world, source, VerifyRunner.Worker, command: "make check");
        await WriteSeed.VerificationAsync(world, source, VerifyRunner.Orchestrator, command: "make check", passed: false);

        var refused = await Inherit(world, WriteSeed.Orchestrator);

        Assert.True(refused.Refused, refused.Text);
        Assert.Contains("1.2 has no passed verification of its own that its done guard accepts", refused.Text, StringComparison.Ordinal);
        Assert.Empty(await RowsAsync(world, world.TaskId));
    }

    [Fact]
    public async Task Inherited_from_a_verification_older_than_the_inheriting_item_is_refused()
    {
        var world = await WorldAsync();
        await SourceAsync(world, "1.2");
        var newer = await WriteSeed.ChildAsync(world, world.PhaseId, "1.3", status: ItemStatus.InProgress);
        await using (var db = fixture.NewContext())
        {
            var item = await db.Items.FirstAsync(i => i.Id == newer, Ct);
            item.VerifyCmd = Planned;
            item.StartedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(Ct);
        }

        var refused = await world.Writer.VerifyAsync(
            world.WorkspaceId, "1.3", WriteSeed.Orchestrator, null, null, true, null, null, null, Ct,
            "inherited", Lent, "1.2");
        var bundled = await Close(world, "1.3", Inherited());

        Assert.True(refused.Refused, refused.Text);
        RefusalShape.SelfCorrecting(refused.Text);
        Assert.Contains("before 1.3 was created", refused.Text, StringComparison.Ordinal);
        Assert.Contains("old evidence cannot close newer work", refused.Text, StringComparison.Ordinal);
        Assert.True(bundled.Refused, bundled.Text);
        Assert.Empty(await RowsAsync(world, newer));
        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.3"));
    }

    [Fact]
    public async Task Inherited_from_an_item_whose_own_pass_is_itself_inherited_is_refused()
    {
        var world = await WorldAsync();
        var middle = await WriteSeed.ChildAsync(world, world.PhaseId, "1.3", status: ItemStatus.InProgress);
        await SourceAsync(world, "1.2");

        var lent = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.3", "done", WriteSeed.Orchestrator, Inherited(by: "1.2"), Ct);
        Assert.False(lent.Refused, lent.Text);
        Assert.Equal("inherited", Assert.Single(await RowsAsync(world, middle)).Basis);

        var refused = await Inherit(world, WriteSeed.Orchestrator, by: "1.3");

        Assert.True(refused.Refused, refused.Text);
        Assert.Contains("an inherited one does not lend itself again", refused.Text, StringComparison.Ordinal);
        Assert.Empty(await RowsAsync(world, world.TaskId));
    }

    /// <summary>The guard reads the source at close time: an inheritance recorded while it held lends nothing once reopened.</summary>
    [Fact]
    public async Task Inherited_evidence_stops_satisfying_the_guard_once_its_source_is_reopened()
    {
        var world = await WorldAsync();
        var source = await SourceAsync(world, "1.2");
        Assert.False((await Inherit(world, WriteSeed.Orchestrator)).Refused);
        await WriteSeed.StatusAsync(world, source, ItemStatus.InProgress);

        var refused = await Close(world, "1.1", new StatusArgs(Commit: "a1b2c3d"));

        Assert.True(refused.Refused, refused.Text);
        Assert.Contains("no verification with run_by=orchestrator", refused.Text, StringComparison.Ordinal);
        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.1"));
    }

    // ── shown and counted as what it is ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Substitute_and_inherited_read_as_what_they_are_in_work_get_the_brief_history_and_audit()
    {
        var world = await WorldAsync();
        Assert.False((await Close(world, "1.1", Substituted())).Refused);
        var lender = await SourceAsync(world, "1.2");
        var borrower = await WriteSeed.ChildAsync(world, world.PhaseId, "1.4", status: ItemStatus.InProgress);
        await SourceVerifiedAgainAsync(world, "1.2");
        Assert.False((await Close(world, "1.4", Inherited())).Refused);
        Assert.NotEqual(lender, borrower);

        var substitute = $"Substitute: {Instead} — {Why}";
        var inherited = $"Inherited from run-a/1.2 — {Lent}";

        var got = Unwrapped(await world.Reader.GetAsync(await world.ScopeAsync("run-a"), ["1.1", "1.4"], [], Ct));
        Assert.Contains($"evidence ✓ {substitute}: {Printed} by orchestrator", got, StringComparison.Ordinal);
        Assert.Contains($"evidence ✓ {inherited}", got, StringComparison.Ordinal);
        Assert.DoesNotContain("⚠ no verify", got, StringComparison.Ordinal);

        var brief = Unwrapped(await world.Reader.BriefAsync(await world.ScopeAsync("1.1"), "resume", Ct));
        Assert.Contains($"LAST VERIFY {substitute}: {Printed}", brief, StringComparison.Ordinal);

        var history = Unwrapped(await world.Reader.HistoryAsync(world.WorkspaceId, await world.ScopeAsync("run-a"), 0, 50, Ct));
        Assert.Contains(substitute, history, StringComparison.Ordinal);
        Assert.Contains(inherited, history, StringComparison.Ordinal);

        var audit = await world.Reader.AuditAsync(await world.ScopeAsync("run-a"), Ct);
        Assert.Contains("done-substitute (1)", audit, StringComparison.Ordinal);
        Assert.Contains("done-inherited (1)", audit, StringComparison.Ordinal);
        Assert.Contains(substitute, Unwrapped(audit), StringComparison.Ordinal);
        Assert.Contains(inherited, Unwrapped(audit), StringComparison.Ordinal);
        Assert.DoesNotContain("done-unverified", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Substitute_and_inherited_closes_are_counted_per_basis_and_never_as_planned_passes()
    {
        var world = await WorldAsync();
        Assert.False((await Close(world, "1.1", Substituted())).Refused);
        await SourceAsync(world, "1.2");
        var borrower = await WriteSeed.ChildAsync(world, world.PhaseId, "1.4", status: ItemStatus.InProgress);
        await SourceVerifiedAgainAsync(world, "1.2");
        Assert.False((await Close(world, "1.4", Inherited())).Refused);

        var board = new BoardQueries(fixture.DataSource);
        var deviated = await board.DoneDeviatedAsync(world.RunId, Ct);
        Assert.Equal(
            [(world.TaskId, EvidenceBasis.Substitute), (borrower, EvidenceBasis.Inherited)],
            deviated.Select(d => (d.Id, d.Basis)).OrderBy(d => d.Basis));
        Assert.DoesNotContain(await board.DoneUnverifiedAsync(world.RunId, Ct), u => u.Id == world.TaskId || u.Id == borrower);
        Assert.DoesNotContain(await board.DoneConfirmedAsync(world.RunId, Ct), u => u.Id == world.TaskId || u.Id == borrower);

        var facts = (await board.FactsAsync([world.TaskId, borrower], Ct)).ToDictionary(f => f.Id);
        Assert.Equal((0, 1, 0), (facts[world.TaskId].OrchestratorVerifications, facts[world.TaskId].Substitutes, facts[world.TaskId].Inherits));
        Assert.Equal((0, 0, 1), (facts[borrower].OrchestratorVerifications, facts[borrower].Substitutes, facts[borrower].Inherits));

        await using var server = await AppServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);
        var http = V1Http.Bearer(server, ReadServer.ControllerToken);

        var honesty = (await V1Http.GetAsync(http, "/api/v1/overview")).GetProperty("honesty");
        Assert.Equal(
            (1, 1, 0, 0),
            (honesty.GetProperty("substitute").GetInt32(), honesty.GetProperty("inherited").GetInt32(),
                honesty.GetProperty("confirmed").GetInt32(), honesty.GetProperty("doneUnverified").GetInt32()));

        var page = await V1Http.GetAsync(http, $"/api/v1/items/{world.TaskId}");
        var evidence = Assert.Single(page.GetProperty("verifications").EnumerateArray());
        Assert.Equal(("substitute", Why), (evidence.GetProperty("basis").GetString(), evidence.GetProperty("reason").GetString()));

        var lent = Assert.Single((await V1Http.GetAsync(http, $"/api/v1/items/{borrower}")).GetProperty("verifications").EnumerateArray());
        Assert.Equal(("inherited", "run-a/1.2"), (lent.GetProperty("basis").GetString(), lent.GetProperty("inheritedFrom").GetString()));

        var rows = (await V1Http.GetAsync(http, $"/api/v1/runs/{world.RunId}/board")).GetProperty("rows").EnumerateArray().ToList();
        var flags = (string reference) => Assert.Single(rows, r => r.GetProperty("item").GetProperty("ref").GetString() == reference)
            .GetProperty("flags").EnumerateArray().Select(f => f.GetString()).ToList();
        Assert.Contains("substitute", flags("1.1"));
        Assert.Contains("inherited", flags("1.4"));
        Assert.DoesNotContain("done_unverified", flags("1.1").Concat(flags("1.4")));
    }

    // ── the guard, as a pure function ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Condition_2_accepts_each_basis_only_from_the_orchestrator_and_with_what_it_needs()
    {
        static DoneFacts Facts(params VerificationFact[] v)
            => new("1.1", "task", Planned, RequiresVerify: true, RequiresCommit: false, HasCommit: false, [], v, [], []);

        Assert.Empty(DoneGuard.Evaluate(Facts(new VerificationFact(true, Instead, VerifyRunner.Orchestrator, Basis: EvidenceBasis.Substitute, Reason: Why))));
        Assert.Single(DoneGuard.Evaluate(Facts(new VerificationFact(true, Instead, VerifyRunner.Orchestrator, Basis: EvidenceBasis.Substitute))));
        Assert.Single(DoneGuard.Evaluate(Facts(new VerificationFact(true, Instead, VerifyRunner.Worker, Basis: EvidenceBasis.Substitute, Reason: Why))));
        Assert.Single(DoneGuard.Evaluate(Facts(new VerificationFact(false, Instead, VerifyRunner.Orchestrator, Basis: EvidenceBasis.Substitute, Reason: Why))));

        Assert.Empty(DoneGuard.Evaluate(Facts(new VerificationFact(true, null, VerifyRunner.Orchestrator, Basis: EvidenceBasis.Inherited, Reason: Lent, SourceHolds: true))));
        Assert.Single(DoneGuard.Evaluate(Facts(new VerificationFact(true, null, VerifyRunner.Orchestrator, Basis: EvidenceBasis.Inherited, Reason: Lent, SourceHolds: false))));
        Assert.Single(DoneGuard.Evaluate(Facts(new VerificationFact(true, null, VerifyRunner.Worker, Basis: EvidenceBasis.Inherited, Reason: Lent, SourceHolds: true))));

        // Planned keeps 3.3.0's command match; only a substitute says it ran something else.
        Assert.Single(DoneGuard.Evaluate(Facts(new VerificationFact(true, Instead, VerifyRunner.Orchestrator))));
        Assert.Empty(DoneGuard.Evaluate(Facts(new VerificationFact(true, Planned, VerifyRunner.Orchestrator))));
    }

    // ── migration ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The backfill, run for real: the migration's own Down and Up statements inside a transaction that is rolled back,
    /// over two rows written the 3.3.0 way — a person's confirmation and a command's run.
    /// </summary>
    [Fact]
    public async Task Backfill_marks_a_confirmation_confirmed_and_every_other_row_planned()
    {
        var world = await WorldAsync();
        var sql = (IEnumerable<MigrationOperation> operations) => string.Join(
            "\n", operations.OfType<SqlOperation>().Select(o => o.Sql));
        var migration = new TypedEvidence();

        await using var connection = await fixture.DataSource.OpenConnectionAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);

        await connection.ExecuteAsync(sql(migration.DownOperations), transaction: transaction);

        var run = Guid.CreateVersion7();
        var word = Guid.CreateVersion7();
        await connection.ExecuteAsync(
            """
            INSERT INTO verification (id, workspace_id, item_id, command, result_line, passed, run_by)
            VALUES (@run, @ws, @item, 'make check', 'Passed! 3/3', true, 'orchestrator');
            INSERT INTO verification (id, workspace_id, item_id, command, result_line, passed, run_by, confirmed_by, quote)
            VALUES (@word, @ws, @item, NULL, 'it is placed', true, 'human', 'Dana', 'it is placed');
            """,
            new { run, word, ws = world.WorkspaceId, item = world.TaskId },
            transaction);

        await connection.ExecuteAsync(sql(migration.UpOperations), transaction: transaction);

        var bases = (await connection.QueryAsync<(Guid Id, string Basis, string? Reason, Guid? Source)>(
                "SELECT id, basis, reason, inherited_from FROM verification WHERE item_id = @item",
                new { item = world.TaskId },
                transaction))
            .ToDictionary(r => r.Id);

        Assert.Equal(("planned", (string?)null, (Guid?)null), (bases[run].Basis, bases[run].Reason, bases[run].Source));
        Assert.Equal(("confirmed", (string?)null, (Guid?)null), (bases[word].Basis, bases[word].Reason, bases[word].Source));

        await transaction.RollbackAsync(Ct);
    }

    [Theory]
    [InlineData("INSERT INTO verification (id, workspace_id, item_id, command, result_line, passed, run_by, basis) VALUES (gen_random_uuid(), @ws, @item, 'make', 'ok', true, 'orchestrator', 'substitute')", "verification_substitute_whole")]
    [InlineData("INSERT INTO verification (id, workspace_id, item_id, result_line, passed, run_by, basis, reason) VALUES (gen_random_uuid(), @ws, @item, 'ok', true, 'orchestrator', 'inherited', 'why')", "verification_inherited_whole")]
    [InlineData("INSERT INTO verification (id, workspace_id, item_id, result_line, passed, run_by, basis) VALUES (gen_random_uuid(), @ws, @item, 'ok', true, 'orchestrator', 'borrowed')", "verification_basis_known")]
    [InlineData("INSERT INTO verification (id, workspace_id, item_id, result_line, passed, run_by, reason) VALUES (gen_random_uuid(), @ws, @item, 'ok', true, 'orchestrator', 'why')", "verification_reason_deviation")]
    public async Task The_schema_refuses_a_half_written_basis(string insert, string constraint)
    {
        var world = await WorldAsync();
        await using var connection = await fixture.DataSource.OpenConnectionAsync(Ct);

        var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(
            () => connection.ExecuteAsync(insert, new { ws = world.WorkspaceId, item = world.TaskId }));

        Assert.Equal(constraint, refused.ConstraintName);
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static string Unwrapped(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    /// <summary>Task 1.1 in progress, verify_cmd <see cref="Planned"/>, one ticked criterion.</summary>
    private async Task<WriteWorld> WorldAsync()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.CriterionAsync(world, world.TaskId, 1, "the guard holds", ticked: true);

        await using var db = fixture.NewContext();
        var item = await db.Items.FirstAsync(i => i.Id == world.TaskId, Ct);
        item.Status = ItemStatus.InProgress;
        item.StartedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(Ct);

        return world;
    }

    /// <summary>A source item, created now and verified by the orchestrator now: after everything created before it.</summary>
    private static async Task<Guid> SourceAsync(WriteWorld world, string reference, ItemStatus status = ItemStatus.Done)
    {
        var source = await WriteSeed.ChildAsync(world, world.PhaseId, reference, status: status);
        await SourceVerifiedAgainAsync(world, reference);
        return source;
    }

    private static async Task SourceVerifiedAgainAsync(WriteWorld world, string reference)
    {
        var verified = await world.Writer.VerifyAsync(
            world.WorkspaceId, reference, WriteSeed.Orchestrator, "dotnet test", "Passed! Failed: 0, Passed: 412", true,
            null, null, null, Ct);
        Assert.False(verified.Refused, verified.Text);
    }

    private static Task<WriteResult> Substitute(WriteWorld world, Actor actor, string? reason = Why)
        => world.Writer.VerifyAsync(
            world.WorkspaceId, "1.1", actor, Instead, Printed, true, null, null, null, Ct, "substitute", reason);

    private static Task<WriteResult> Inherit(WriteWorld world, Actor actor, string? reason = Lent, string? by = "1.2")
        => world.Writer.VerifyAsync(
            world.WorkspaceId, "1.1", actor, null, null, true, null, null, null, Ct, "inherited", reason, by);

    private static StatusArgs Substituted(string? reason = Why)
        => new(Commit: "a1b2c3d", Verify: new VerifyArg(Command: Instead, ResultLine: Printed, Passed: true, Basis: "substitute", Reason: reason));

    private static StatusArgs Inherited(string? reason = Lent, string? by = "1.2")
        => new(Commit: "a1b2c3d", Verify: new VerifyArg(Basis: "inherited", Reason: reason, By: by));

    private static Task<WriteResult> Close(WriteWorld world, string reference, StatusArgs args)
        => world.Writer.StatusAsync(world.WorkspaceId, reference, "done", WriteSeed.Orchestrator, args, Ct);

    private static async Task<WriteResult> CloseAfter(WriteWorld world, WriteResult recorded)
    {
        Assert.False(recorded.Refused, recorded.Text);
        return await Close(world, "1.1", new StatusArgs(Commit: "a1b2c3d"));
    }

    private async Task<IReadOnlyList<(string Basis, string? Command, string? Reason, bool Passed, string RunBy, Guid? Source)>> RowsAsync(
        WriteWorld world,
        Guid itemId)
    {
        await using var connection = await fixture.DataSource.OpenConnectionAsync(Ct);
        return [.. await connection.QueryAsync<(string, string?, string?, bool, string, Guid?)>(
            "SELECT basis, command, reason, passed, run_by::text, inherited_from FROM verification WHERE item_id = @id ORDER BY at",
            new { id = itemId })];
    }

    /// <summary>Everything a refused write could have touched on 1.1, as one comparable value.</summary>
    private async Task<string> TraceAsync(WriteWorld world)
    {
        await using var db = fixture.NewContext();
        var verifications = await db.Verifications.CountAsync(v => v.ItemId == world.TaskId, Ct);
        var events = await db.Events.CountAsync(e => e.ItemId == world.TaskId && e.Kind != "refused", Ct);
        var item = await db.Items.FirstAsync(i => i.Id == world.TaskId, Ct);
        return $"v={verifications} e={events} s={item.Status} r={item.Revision} cmd={item.VerifyCmd}";
    }
}
