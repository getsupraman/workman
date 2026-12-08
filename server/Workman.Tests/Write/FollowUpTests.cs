using System.Text.Json;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Workman.Core.Board;
using Workman.Core.Data;
using Workman.Core.Domain;
using Workman.Core.Queries;
using Workman.Core.Writing;
using Workman.Tests.App.V1;
using Workman.Tests.Store;
using Xunit;
using static Workman.Tests.Store.Tokens;

namespace Workman.Tests.Write;

/// <summary>
/// ops-feedback/7 (doc 16 §7): waiting as state. <c>work_status(ref, "blocked", reason:, follow_up:)</c> stores a chase
/// date as <c>due</c> is stored; leaving <c>blocked</c> by any move clears it; the agenda, work_next and Needs you →
/// waiting list it by that date; and a <c>wait</c> may sit directly under a project.
/// </summary>
[Collection(StoreCollection.Name)]
public sealed class FollowUpTests(PostgresFixture fixture)
{
    private const string Waits = "the vendor's signed quote";

    [Fact]
    public async Task FollowUp_blocked_with_a_follow_up_stores_it_and_work_get_and_the_board_show_it()
    {
        var world = await WriteSeed.CreateAsync(fixture);

        var blocked = await Block(world, "1.1", "2099-01-15");

        Assert.False(blocked.Refused, blocked.Text);
        Assert.Contains("chase   2099-01-15", blocked.Text, StringComparison.Ordinal);
        Assert.Equal((new DateOnly(2099, 1, 15), (DateTimeOffset?)null), await StoredAsync(world, world.TaskId));
        Assert.Contains("dates_changed", await WriteSeed.EventKindsAsync(world, world.TaskId));

        var got = await world.Reader.GetAsync(await world.ScopeAsync("run-a"), ["1.1"], [], Ct);
        Assert.Contains("follow_up 2099-01-15", got, StringComparison.Ordinal);

        var instant = await WriteSeed.ChildAsync(world, world.PhaseId, "1.2");
        Assert.False((await Block(world, "1.2", "2099-01-15T17:00:00+01:00")).Refused);
        Assert.Equal(((DateOnly?)null, new DateTimeOffset(2099, 1, 15, 16, 0, 0, TimeSpan.Zero)), await StoredAsync(world, instant));

        await using var server = await V1Http.StartAsync(fixture, world.Slug);
        var http = await V1Http.ReaderAsync(server);
        var page = await V1Http.GetAsync(http, $"/api/v1/items/{world.TaskId}");
        Assert.Equal("2099-01-15", page.GetProperty("followUp").GetString());
        var board = await V1Http.GetAsync(http, $"/api/v1/runs/{world.RunId}/board");
        Assert.Equal("2099-01-15", V1Http.ByRef(V1Http.Array(board, "rows"), "1.1").GetProperty("followUp").GetString());
    }

    [Fact]
    public async Task FollowUp_blocked_without_a_follow_up_works_as_before()
    {
        var world = await WriteSeed.CreateAsync(fixture);

        var blocked = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", "blocked", WriteSeed.Orchestrator, new StatusArgs(Reason: Waits), Ct);

        Assert.False(blocked.Refused, blocked.Text);
        Assert.DoesNotContain("chase", blocked.Text, StringComparison.Ordinal);
        Assert.Equal(ItemStatus.Blocked, await world.StatusAsync("1.1"));
        Assert.Equal(((DateOnly?)null, (DateTimeOffset?)null), await StoredAsync(world, world.TaskId));
        Assert.DoesNotContain("dates_changed", await WriteSeed.EventKindsAsync(world, world.TaskId));
    }

    [Theory]
    [InlineData("in_progress")]
    [InlineData("ready")]
    [InlineData("review")]
    [InlineData("cancelled")]
    public async Task FollowUp_on_a_status_other_than_blocked_is_refused_naming_the_blocked_call(string to)
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.StatusAsync(world, world.TaskId, ItemStatus.InProgress);

        var refused = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", to, WriteSeed.Orchestrator, new StatusArgs(Reason: Waits, FollowUp: "2099-01-15"), Ct);

        Assert.True(refused.Refused, refused.Text);
        RefusalShape.SelfCorrecting(refused.Text);
        Assert.Contains("to:\"blocked\"", refused.Text, StringComparison.Ordinal);
        Assert.Contains("follow_up", refused.Text, StringComparison.Ordinal);
        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.1"));
        Assert.Equal(((DateOnly?)null, (DateTimeOffset?)null), await StoredAsync(world, world.TaskId));
    }

    [Fact]
    public async Task FollowUp_that_is_not_a_date_is_refused_and_nothing_moves()
    {
        var world = await WriteSeed.CreateAsync(fixture);

        var refused = await Block(world, "1.1", "next friday");

        Assert.True(refused.Refused, refused.Text);
        RefusalShape.SelfCorrecting(refused.Text);
        Assert.Contains("follow_up:\"2026-11-20\"", refused.Text, StringComparison.Ordinal);
        Assert.Equal(ItemStatus.Open, await world.StatusAsync("1.1"));
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("in_progress")]
    [InlineData("cancelled")]
    public async Task FollowUp_is_cleared_by_a_plain_move_out_of_blocked_and_the_clearing_is_journalled(string to)
    {
        var world = await WriteSeed.CreateAsync(fixture);
        Assert.False((await Block(world, "1.1", "2099-01-15")).Refused);

        var moved = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", to, WriteSeed.Orchestrator, new StatusArgs(Reason: "the quote arrived"), Ct);

        Assert.False(moved.Refused, moved.Text);
        await AssertClearedAsync(world, world.TaskId);
    }

    [Fact]
    public async Task FollowUp_is_cleared_when_a_blocked_wait_closes_with_its_reason()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var wait = await WriteSeed.ChildAsync(world, world.PhaseId, "W1", kind: "wait");
        Assert.False((await Block(world, "W1", "2099-01-15")).Refused);

        var closed = await world.Writer.StatusAsync(
            world.WorkspaceId, "W1", "done", WriteSeed.Orchestrator, new StatusArgs(Reason: "the quote arrived"), Ct);

        Assert.False(closed.Refused, closed.Text);
        Assert.Equal(ItemStatus.Done, await world.StatusAsync("W1"));
        await AssertClearedAsync(world, wait);
    }

    [Fact]
    public async Task FollowUp_is_cleared_when_a_worker_closes_a_blocked_wait_with_work_report()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var wait = await WriteSeed.ChildAsync(world, world.PhaseId, "W1", kind: "wait");
        Assert.False((await Block(world, "W1", "2099-01-15")).Refused);

        var closed = await world.Writer.ReportAsync(
            world.WorkspaceId, "W1", WriteSeed.Worker, new ReportArgs("done", Verify: "the quote arrived"), Ct);

        Assert.False(closed.Refused, closed.Text);
        Assert.Equal(ItemStatus.Done, await world.StatusAsync("W1"));
        await AssertClearedAsync(world, wait);
    }

    [Fact]
    public async Task FollowUp_is_cleared_by_the_one_call_close_of_a_blocked_finding()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var finding = await WriteSeed.ChildAsync(world, world.TaskId, "F-01", "finding", severity: "minor");
        Assert.False((await Block(world, "F-01", "2099-01-15")).Refused);

        var closed = await world.Writer.StatusAsync(
            world.WorkspaceId, "F-01", "done", WriteSeed.Orchestrator,
            new StatusArgs(Reason: "fixed upstream", Verify: new VerifyArg("dotnet test", "Passed! Failed: 0, Passed: 3", true)), Ct);

        Assert.False(closed.Refused, closed.Text);
        Assert.Equal(ItemStatus.Done, await world.StatusAsync("F-01"));
        await AssertClearedAsync(world, finding);
    }

    [Fact]
    public async Task FollowUp_is_cleared_when_a_blocked_item_is_deferred()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.SecondRunAsync(world, "backlog");
        Assert.False((await Block(world, "1.1", "2099-01-15")).Refused);

        var deferred = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", "deferred", WriteSeed.Orchestrator,
            new StatusArgs(Reason: "belongs in the next run", Target: "backlog"), Ct);

        Assert.False(deferred.Refused, deferred.Text);
        await AssertClearedAsync(world, world.TaskId);
    }

    [Fact]
    public async Task FollowUp_agenda_lists_the_chases_overdue_first_then_by_date_and_prints_no_section_when_none_is_set()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

        var before = await Reader(world, now).AgendaAsync(
            await world.ScopeAsync("run-a"), DateValue.Parse("2026-11-22").Value!.Value, null, Ct);
        Assert.DoesNotContain("FOLLOW-UP", before, StringComparison.Ordinal);
        Assert.Empty((await AgendaAsync(world, now)).Waiting);

        foreach (var (reference, day) in new[]
                 {
                     ("1.2", "2026-12-01"), ("1.3", "2026-11-18"), ("1.4", "2026-11-25"), ("1.5", "2026-11-10"),
                 })
        {
            await WriteSeed.ChildAsync(world, world.PhaseId, reference);
            Assert.False((await Block(world, reference, day)).Refused);
        }

        var agenda = await AgendaAsync(world, now);
        Assert.Equal(["1.5", "1.3", "1.4", "1.2"], agenda.Waiting.Select(r => r.Ref));
        Assert.Equal([true, true, false, false], agenda.Waiting.Select(r => r.ChaseOverdue));

        var text = await Reader(world, now).AgendaAsync(
            await world.ScopeAsync("run-a"), DateValue.Parse("2026-11-22").Value!.Value, null, Ct);
        Assert.Contains("WAITING, BY FOLLOW-UP (4)", text, StringComparison.Ordinal);
        Assert.Contains("chase 2026-11-10, overdue", text, StringComparison.Ordinal);
        Assert.True(
            text.IndexOf("chase 2026-11-18", StringComparison.Ordinal) < text.IndexOf("chase 2026-11-25", StringComparison.Ordinal),
            text);
    }

    [Fact]
    public async Task FollowUp_work_next_shows_blocked_items_with_their_chase_date_an_overdue_chase_first()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var scope = await world.ScopeAsync("run-a");

        Assert.DoesNotContain("chase", await Reader(world, now).NextAsync(scope, 10, null, Ct), StringComparison.Ordinal);

        await WriteSeed.ChildAsync(world, world.PhaseId, "1.2");
        await WriteSeed.ChildAsync(world, world.PhaseId, "1.3");
        Assert.False((await Block(world, "1.2", "2026-12-01")).Refused);
        Assert.False((await Block(world, "1.3", "2026-11-18")).Refused);

        var next = await Reader(world, now).NextAsync(scope, 10, null, Ct);
        Assert.Contains("WAITING  2 of 2 blocked with a chase date under run-a, 1 overdue", next, StringComparison.Ordinal);
        Assert.Contains($"2026-11-18, overdue — waits on: {Waits}", next, StringComparison.Ordinal);
        Assert.True(
            next.IndexOf("2026-11-18", StringComparison.Ordinal) < next.IndexOf("2026-12-01", StringComparison.Ordinal),
            next);
    }

    [Fact]
    public async Task FollowUp_needs_you_puts_a_blocked_item_with_a_chase_date_in_waiting_with_the_date()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.ChildAsync(world, world.PhaseId, "1.2");
        Assert.False((await Block(world, "1.2", "2099-01-15")).Refused);
        await WriteSeed.ChildAsync(world, world.PhaseId, "1.3", status: ItemStatus.Blocked);

        await using var server = await V1Http.StartAsync(fixture, world.Slug);
        var inbox = await V1Http.GetAsync(await V1Http.ReaderAsync(server), $"/api/v1/inbox?project={world.ProjectId}");
        var rows = V1Http.Array(inbox, "rows");

        var chased = V1Http.ByRef(rows, "1.2");
        Assert.Equal("waiting", chased.GetProperty("group").GetString());
        Assert.Equal("2099-01-15", chased.GetProperty("followUp").GetString());
        Assert.Equal(JsonValueKind.String, chased.GetProperty("followUpAt").ValueKind);
        Assert.Contains("chase 2099-01-15", chased.GetProperty("what").GetString(), StringComparison.Ordinal);

        var undated = V1Http.ByRef(rows, "1.3");
        Assert.Equal("blocked-undated", undated.GetProperty("group").GetString());
        Assert.Equal(JsonValueKind.Null, undated.GetProperty("followUp").ValueKind);
    }

    [Fact]
    public async Task FollowUp_a_wait_is_created_under_a_project_and_a_task_there_is_still_refused()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        string project;
        await using (var db = fixture.NewContext())
        {
            project = (await db.Items.SingleAsync(i => i.Id == world.ProjectId, Ct)).Ref;
        }

        var wait = await world.Writer.CreateAsync(world.WorkspaceId, WriteSeed.Orchestrator,
            [new NewItemArg("wait", "Waits on the client's budget", Ref: "client-budget", Parent: project)], Ct);
        Assert.False(wait.Refused, wait.Text);

        var task = await world.Writer.CreateAsync(world.WorkspaceId, WriteSeed.Orchestrator,
            [new NewItemArg("task", "A task under the project", Parent: project, VerifyCmd: "dotnet test", Criteria: ["it holds"])], Ct);
        Assert.True(task.Refused, task.Text);
        Assert.Contains("a task sits under a phase or a run or a task", task.Text, StringComparison.Ordinal);

        await using var check = fixture.NewContext();
        Assert.Equal(world.ProjectId, (await check.Items.SingleAsync(
            i => i.WorkspaceId == world.WorkspaceId && i.Title == "Waits on the client's budget", Ct)).ParentId);
        Assert.False(await check.Items.AnyAsync(i => i.WorkspaceId == world.WorkspaceId && i.Title == "A task under the project", Ct));
        Assert.Equal(
            ["phase", "project", "run", "task"],
            (await check.ItemKinds.SingleAsync(k => k.Key == "wait", Ct)).AllowedParentKinds.Order());
    }

    [Fact]
    public async Task FollowUp_the_migration_goes_up_down_and_up_again()
    {
        const string before = "20261204120000_RefusalTally";
        var database = $"mig_{Guid.CreateVersion7():n}";
        await using (var admin = await fixture.DataSource.OpenConnectionAsync(Ct))
        {
            await admin.ExecuteAsync($"CREATE DATABASE {database};");
        }

        var connectionString = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = database }.ConnectionString;
        const string columns =
            "SELECT count(*) FROM information_schema.columns WHERE table_name = 'item' AND column_name IN ('follow_up_on','follow_up_at');";
        const string parents = "SELECT array_to_string(allowed_parent_kinds, ',') FROM item_kind WHERE key = 'wait';";

        try
        {
            await using (var context = new WorkmanDbContext(WorkmanDbContextOptions.Build(connectionString)))
            {
                await context.Database.MigrateAsync(Ct);
            }

            await using (var connection = new NpgsqlConnection(connectionString))
            {
                Assert.Equal(2, await connection.ExecuteScalarAsync<int>(columns));
                Assert.Contains("project", (await connection.ExecuteScalarAsync<string>(parents))!.Split(','));
            }

            await using (var context = new WorkmanDbContext(WorkmanDbContextOptions.Build(connectionString)))
            {
                await context.GetService<IMigrator>().MigrateAsync(before, Ct);
            }

            await using (var connection = new NpgsqlConnection(connectionString))
            {
                Assert.Equal(0, await connection.ExecuteScalarAsync<int>(columns));
                Assert.DoesNotContain("project", (await connection.ExecuteScalarAsync<string>(parents))!.Split(','));
            }

            await using (var context = new WorkmanDbContext(WorkmanDbContextOptions.Build(connectionString)))
            {
                await context.Database.MigrateAsync(Ct);
                Assert.Empty(await context.Database.GetPendingMigrationsAsync(Ct));
            }

            await using (var connection = new NpgsqlConnection(connectionString))
            {
                Assert.Equal(2, await connection.ExecuteScalarAsync<int>(columns));
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = await fixture.DataSource.OpenConnectionAsync(Ct);
            await admin.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE);");
        }
    }

    private static Task<WriteResult> Block(WriteWorld world, string reference, string followUp)
        => world.Writer.StatusAsync(
            world.WorkspaceId, reference, "blocked", WriteSeed.Orchestrator, new StatusArgs(Reason: Waits, FollowUp: followUp), Ct);

    private static async Task<(DateOnly? On, DateTimeOffset? At)> StoredAsync(WriteWorld world, Guid itemId)
    {
        await using var connection = await world.Fixture.DataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT follow_up_on, follow_up_at FROM item WHERE id = @id;", connection);
        command.Parameters.AddWithValue("id", itemId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return (reader.IsDBNull(0) ? null : reader.GetFieldValue<DateOnly>(0),
                reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1));
    }

    /// <summary>The chase date is gone, and a <c>dates_changed</c> event says follow_up went from the date to nothing.</summary>
    private static async Task AssertClearedAsync(WriteWorld world, Guid itemId)
    {
        Assert.Equal(((DateOnly?)null, (DateTimeOffset?)null), await StoredAsync(world, itemId));

        await using var connection = await world.Fixture.DataSource.OpenConnectionAsync(Ct);
        var cleared = await connection.QueryAsync<string>(
            """
            SELECT e.payload->>'from' FROM event e
            WHERE  e.item_id = @id AND e.kind = 'dates_changed' AND e.payload->>'field' = 'follow_up'
              AND  e.payload->>'to' IS NULL
            """,
            new { id = itemId });
        Assert.Equal(["2099-01-15"], cleared);
    }

    private static BoardReader Reader(WriteWorld world, DateTimeOffset now)
        => new(new WorkmanQueries(world.Fixture.DataSource), new BoardQueries(world.Fixture.DataSource), new FixedClock(now));

    private static async Task<Agenda> AgendaAsync(WriteWorld world, DateTimeOffset now)
        => await Reader(world, now).AgendaOfAsync(
            await world.ScopeAsync("run-a"), DateValue.Parse("2026-11-22").Value!.Value, null, Ct);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
