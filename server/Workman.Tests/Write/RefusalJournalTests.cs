using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Workman.Core.Board;
using Workman.Core.Domain;
using Workman.Core.Queries;
using Workman.Core.Rendering;
using Workman.Core.Writing;
using Workman.Tests.Store;
using Xunit;
using static Workman.Tests.App.V1.V1Http;
using static Workman.Tests.Store.Tokens;

namespace Workman.Tests.Write;

/// <summary>
/// doc 16 §4 — a refusal is itself an observation. The refused write still writes nothing; afterwards one minimal
/// <c>refused</c> event is journalled in a transaction of its own, identical refusals inside the window are counted on
/// it, and a failure to journal never changes what the caller is told.
/// </summary>
[Collection(StoreCollection.Name)]
public sealed class RefusalJournalTests(PostgresFixture fixture)
{
    private const string Cmd = "dotnet test --filter Guard";

    private static readonly DateTimeOffset Noon = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_refused_close_writes_nothing_of_the_change_and_one_refused_event_with_its_codes()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.StatusAsync(world, world.TaskId, ItemStatus.InProgress);
        await WriteSeed.CriterionAsync(world, world.TaskId, 1, "the projector replaces facets", ticked: false);
        var before = await TraceAsync(world);

        // A red bundled verification: the one-call close writes it first, then the guard refuses on the result.
        var refused = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator,
            new StatusArgs(Commit: "a1b2c3d", Verify: new VerifyArg(Cmd, "Failed! Failed: 3, Passed: 88", false)), Ct);

        Assert.True(refused.Refused, refused.Text);
        Assert.Equal(before, await TraceAsync(world));
        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.1"));

        var journalled = Assert.Single(await RefusedAsync(world));
        Assert.Equal(world.TaskId, journalled.ItemId);
        Assert.Equal(WriteSeed.Orchestrator.Name, journalled.Actor);
        Assert.Equal(ActorRole.Orchestrator, journalled.Role);

        using var payload = JsonDocument.Parse(journalled.Payload);
        Assert.Equal("work_status", payload.RootElement.GetProperty("tool").GetString());
        Assert.Equal(
            [RefusalCodes.CriteriaUnchecked, RefusalCodes.VerificationMissing, RefusalCodes.VerificationRed],
            payload.RootElement.GetProperty("codes").EnumerateArray().Select(c => c.GetString()!).ToArray());

        // No copy of what the caller sent: only the tool and the codes.
        Assert.Equal(["codes", "tool"], payload.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.DoesNotContain("Failed!", journalled.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("Failed!", journalled.Summary, StringComparison.Ordinal);
        Assert.Equal(1, await TallyAsync(journalled.Seq));
    }

    [Fact]
    public async Task Work_verify_and_work_update_refusals_are_journalled_with_their_codes()
    {
        var world = await WriteSeed.CreateAsync(fixture);

        var noLine = await world.Writer.VerifyAsync(
            world.WorkspaceId, "1.1", WriteSeed.Orchestrator, Cmd, null, true, null, null, null, Ct);
        var unconfirmable = await world.Writer.ConfirmAsync(
            world.WorkspaceId, "1.1", WriteSeed.Orchestrator, "A person", "It works", cancellationToken: Ct);
        var stale = await world.Writer.UpdateAsync(
            world.WorkspaceId, WriteSeed.Orchestrator, "1.1", new UpdateArgs(Title: "Renamed", ExpectedRevision: 99), Ct);

        Assert.True(noLine.Refused && unconfirmable.Refused && stale.Refused);

        var rows = await RefusedAsync(world);
        Assert.Equal(
            ["work_verify:result_line_missing", "work_verify:not_confirmable", "work_update:revision_conflict"],
            rows.Select(r => r.Summary!.Replace(" ", string.Empty, StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public async Task A_refusal_that_never_reaches_an_item_is_not_journalled()
    {
        var world = await WriteSeed.CreateAsync(fixture);

        var unknown = await world.Writer.StatusAsync(
            world.WorkspaceId, "no-such-ref", "done", WriteSeed.Orchestrator, new StatusArgs(), Ct);
        var notAMove = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", "sideways", WriteSeed.Orchestrator, new StatusArgs(), Ct);

        Assert.True(unknown.Refused && notAMove.Refused);
        Assert.Empty(await RefusedAsync(world));
    }

    [Fact]
    public async Task Identical_refusals_inside_the_window_are_counted_on_one_event_and_a_new_one_starts_after_it()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var clock = new MovableClock(Noon);
        var writer = Writer(clock);

        async Task<WriteResult> CloseAsync()
            => await writer.StatusAsync(world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(), Ct);

        await CloseAsync();
        clock.Now = Noon.AddMinutes(RefusalJournal.WindowMinutes - 1);
        await CloseAsync();
        await CloseAsync();

        var first = Assert.Single(await RefusedAsync(world));
        Assert.Equal(3, await TallyAsync(first.Seq));
        Assert.Equal(Noon, first.At);

        // A different refusal of the same item is a different row, inside the window or not.
        await writer.StatusAsync(world.WorkspaceId, "1.1", "blocked", WriteSeed.Orchestrator, new StatusArgs(), Ct);
        Assert.Equal(2, (await RefusedAsync(world)).Count);

        clock.Now = Noon.AddMinutes(RefusalJournal.WindowMinutes + 1);
        await CloseAsync();

        var rows = await RefusedAsync(world);
        Assert.Equal(3, rows.Count);
        Assert.Equal(3, await TallyAsync(rows[0].Seq));
        Assert.Equal(1, await TallyAsync(rows[2].Seq));
        Assert.Equal(rows[0].Summary, rows[2].Summary);
    }

    [Fact]
    public async Task The_same_refusal_by_another_actor_is_its_own_event()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var writer = Writer(new MovableClock(Noon));

        await writer.StatusAsync(world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(), Ct);
        await writer.StatusAsync(world.WorkspaceId, "1.1", "done", WriteSeed.Other, new StatusArgs(), Ct);

        Assert.Equal(
            [WriteSeed.Orchestrator.Name, WriteSeed.Other.Name],
            (await RefusedAsync(world)).Select(r => r.Actor).ToArray());
    }

    [Fact]
    public async Task A_journalling_failure_leaves_the_refusal_exactly_as_it_would_have_been()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.StatusAsync(world, world.TaskId, ItemStatus.InProgress);

        var expected = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(), Ct);
        var journalledBefore = await RefusedAsync(world);

        // Nothing listens on port 1: every journal write fails to connect.
        await using var nowhere = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=2");
        var broken = new WorkWriter(
            fixture.DataSource,
            new BoardQueries(fixture.DataSource),
            new Housekeeping(fixture.DataSource),
            new RefusalJournal(nowhere));

        var actual = await broken.StatusAsync(
            world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(), Ct);

        Assert.Equal(expected.Text, actual.Text);
        Assert.Equal(expected.Refused, actual.Refused);
        Assert.Equal(expected.RefusedItem, actual.RefusedItem);
        Assert.Equal(expected.ReasonCodes, actual.ReasonCodes);
        Assert.True(actual.Refused);
        Assert.Equal(journalledBefore.Count, (await RefusedAsync(world)).Count);
        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.1"));
    }

    [Fact]
    public async Task Work_history_marks_a_refusal_with_its_tool_codes_and_count()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var writer = Writer(new MovableClock(Noon));

        for (var n = 0; n < 3; n++)
        {
            await writer.StatusAsync(world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(), Ct);
        }

        await writer.StatusAsync(world.WorkspaceId, "1.1", "cancelled", WriteSeed.Orchestrator, new StatusArgs(), Ct);

        // A summary wraps whole under its row, indented nine; joined back, each event is one line.
        var history = Regex.Replace(await world.Reader.HistoryAsync(world.WorkspaceId, null, 0, 20, Ct), @"\n {9}(?=\S)", " ");
        var lines = history.Split('\n').Where(l => l.Contains("refused", StringComparison.Ordinal)).ToList();

        Assert.Equal(2, lines.Count);
        Assert.EndsWith("✗ work_status: reason_missing", lines[0], StringComparison.Ordinal);
        Assert.EndsWith("✗ work_status: illegal_move ×3", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_audit_counts_refusals_per_reason_code_and_per_tool_without_calling_them_findings()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.StatusAsync(world, world.TaskId, ItemStatus.InProgress);
        var writer = Writer(new MovableClock(Noon));
        var before = await world.Reader.AuditAsync(await world.ScopeAsync("run-a"), Ct);
        Assert.DoesNotContain("refusals", before, StringComparison.Ordinal);

        await writer.StatusAsync(world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(Commit: "a1b2c3d"), Ct);
        await writer.StatusAsync(world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(Commit: "a1b2c3d"), Ct);
        await writer.VerifyAsync(world.WorkspaceId, "1.1", WriteSeed.Orchestrator, Cmd, null, true, null, null, null, Ct);

        var after = await world.Reader.AuditAsync(await world.ScopeAsync("run-a"), Ct);

        Assert.Contains("refusals (3) — not findings", after, StringComparison.Ordinal);
        Assert.Contains($"  {RefusalCodes.VerificationMissing,-24} 2", after, StringComparison.Ordinal);
        Assert.Contains($"  {RefusalCodes.ResultLineMissing,-24} 1", after, StringComparison.Ordinal);
        Assert.Contains("  by tool: work_status 2, work_verify 1", after, StringComparison.Ordinal);
        Assert.Equal(before.Split('\n')[0], after.Split('\n')[0]);

        // Out of scope, out of the count.
        var other = await world.Reader.AuditAsync(await world.ScopeAsync("2"), Ct);
        Assert.DoesNotContain("refusals", other, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refusals_stay_out_of_attention_and_the_inbox()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.StatusAsync(world, world.TaskId, ItemStatus.InProgress);

        await using var server = await StartAsync(fixture, world.Slug);
        var reader = await ReaderAsync(server);

        var scope = await world.ScopeAsync("run-a");
        var attentionBefore = await world.Reader.AttentionAsync(scope, Ct);
        var inboxBefore = (await GetAsync(reader, $"/api/v1/inbox?project={world.ProjectId}")).GetProperty("rows").ToString();

        for (var n = 0; n < 2; n++)
        {
            await world.Writer.StatusAsync(world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(), Ct);
        }

        Assert.NotEmpty(await RefusedAsync(world));
        Assert.Equal(attentionBefore, await world.Reader.AttentionAsync(scope, Ct));
        Assert.Equal(
            inboxBefore, (await GetAsync(reader, $"/api/v1/inbox?project={world.ProjectId}")).GetProperty("rows").ToString());

        // The read API's journal does show it, marked by kind, filterable, with its count.
        var journal = await GetAsync(reader, $"/api/v1/journal?scope={world.RunId}&kinds=refused");
        var refused = Assert.Single(journal.GetProperty("events").EnumerateArray());
        Assert.Equal("refused", refused.GetProperty("kind").GetString());
        Assert.Equal(2, refused.GetProperty("count").GetInt32());
    }

    /// <summary>A refusal is not progress: an item whose closes keep being refused keeps its old activity, and stays stale.</summary>
    [Fact]
    public async Task An_item_whose_only_recent_events_are_refusals_keeps_its_old_last_activity_and_stays_stale()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var old = DateTimeOffset.UtcNow.AddDays(-3);

        await using (var owner = await fixture.DataSource.OpenConnectionAsync(Ct))
        {
            await using var seed = new NpgsqlCommand(
                """
                UPDATE item SET status = 'in_progress', started_at = @old WHERE id = @task;
                INSERT INTO event (workspace_id, item_id, actor, role, kind, summary, at)
                VALUES (@ws, @task, 'orchestrator-a', 'orchestrator', 'status', '1.1 open → in_progress', @old);
                """,
                owner);
            seed.Parameters.AddWithValue("old", old);
            seed.Parameters.AddWithValue("task", world.TaskId);
            seed.Parameters.AddWithValue("ws", world.WorkspaceId);
            await seed.ExecuteNonQueryAsync(Ct);
        }

        for (var n = 0; n < 2; n++)
        {
            var refused = await world.Writer.StatusAsync(
                world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(Commit: "a1b2c3d"), Ct);
            Assert.True(refused.Refused, refused.Text);
        }

        Assert.NotEmpty(await RefusedAsync(world));

        var board = new BoardQueries(fixture.DataSource);
        var project = Assert.Single(await board.ProjectsAsync(world.WorkspaceId, Ct));
        Assert.Equal(old, project.LastActivityAt!.Value, TimeSpan.FromSeconds(1));

        var run = Assert.Single(
            await new ApiQueries(fixture.DataSource).RunsAsync([world.ProjectId], Ct), r => r.Id == world.RunId);
        Assert.Equal(old, run.LastEventAt!.Value, TimeSpan.FromSeconds(1));

        Assert.Contains(await board.StaleInProgressAsync(world.RunId, 24, Ct), s => s.Id == world.TaskId);
        Assert.Contains(
            await world.Reader.AttentionAsync(await world.ScopeAsync("run-a"), Ct),
            l => l.Rank == AttentionRank.StaleInProgress && l.Ref == "1.1");
    }

    private WorkWriter Writer(TimeProvider clock)
        => new(
            fixture.DataSource,
            new BoardQueries(fixture.DataSource),
            new Housekeeping(fixture.DataSource),
            new RefusalJournal(fixture.DataSource, clock));

    private async Task<List<Event>> RefusedAsync(WriteWorld world)
    {
        await using var db = fixture.NewContext();
        return await db.Events
            .Where(e => e.WorkspaceId == world.WorkspaceId && e.Kind == RefusalJournal.Kind)
            .OrderBy(e => e.Seq)
            .ToListAsync(Ct);
    }

    private async Task<int> TallyAsync(long seq)
    {
        await using var connection = await fixture.DataSource.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count FROM refusal_tally WHERE event_seq = @seq;", connection);
        command.Parameters.AddWithValue("seq", seq);
        return (int)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Everything the refused close could have written, apart from the refused event itself.</summary>
    private async Task<string> TraceAsync(WriteWorld world)
    {
        await using var db = fixture.NewContext();

        var verifications = await db.Verifications.CountAsync(v => v.ItemId == world.TaskId, Ct);
        var ticks = await db.ItemCriteria.CountAsync(c => c.ItemId == world.TaskId && c.Checked, Ct);
        var events = await db.Events.CountAsync(e => e.ItemId == world.TaskId && e.Kind != RefusalJournal.Kind, Ct);
        var item = await db.Items.FirstAsync(i => i.Id == world.TaskId, Ct);

        return $"v={verifications} t={ticks} e={events} s={item.Status} r={item.Revision}";
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
