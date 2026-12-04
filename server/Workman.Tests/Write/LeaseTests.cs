using Dapper;
using Microsoft.EntityFrameworkCore;
using Workman.Core.Domain;
using Workman.Core.Rendering;
using Workman.Core.Writing;
using Workman.Tests.Store;
using Xunit;
using static Workman.Tests.Store.Tokens;

namespace Workman.Tests.Write;

/// <summary>
/// doc 16 §2 (W7) — leases, not facts. Time changes a lease and nothing else: a lapsed claim is released and
/// journalled, the item stays <c>in_progress</c>, and it is shown as unattended — offered as resume or take over,
/// never as fresh work — until an actor moves it.
/// </summary>
[Collection(StoreCollection.Name)]
public sealed class LeaseTests(PostgresFixture fixture)
{
    [Fact]
    public async Task The_sweep_releases_an_expired_lease_and_leaves_the_status_alone()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await Start(world, "1.1", WriteSeed.Orchestrator);
        await WriteSeed.ExpireClaimAsync(world, world.TaskId);

        Assert.Equal(1, await WriteSeed.Keeper(fixture).SweepAsync(world.WorkspaceId, Ct));

        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.1"));
        var summary = await SummaryAsync(world, "claim_expired");
        Assert.Equal("1.1 claim by orchestrator-a expired — lease released, status unchanged", summary);
        Assert.DoesNotContain("ready", summary, StringComparison.Ordinal);

        await using var db = fixture.NewContext();
        Assert.Equal(0, await db.Claims.CountAsync(c => c.ItemId == world.TaskId && c.ReleasedAt == null, Ct));
    }

    [Fact]
    public async Task Revoking_or_releasing_the_holding_session_releases_the_lease_and_leaves_the_status_alone()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.ChildAsync(world, world.PhaseId, "1.2");
        var controller = await ControllerAsync(world, "ctl-a");
        var worker = await SessionAsync(world, "wk-a", ActorRole.Worker);
        var second = await SessionAsync(world, "wk-b", ActorRole.Worker);
        var sessions = new SessionStore(fixture.DataSource);

        Assert.False((await Start(world, "1.1", controller, forSession: "wk-a")).Refused);
        Assert.Equal(ReleaseOutcome.Released, (await sessions.ReleaseNameAsync(world.WorkspaceId, worker, controller, Ct)).Outcome);
        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.1"));
        Assert.Contains("claim_session_released", await WriteSeed.EventKindsAsync(world, world.TaskId));

        var t12 = (await world.ItemAsync("1.2")).Id;
        Assert.False((await Start(world, "1.2", controller, forSession: "wk-b")).Refused);
        await sessions.RevokeAsync(second, controller, Ct);
        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.2"));
        Assert.Contains("claim_revoked", await WriteSeed.EventKindsAsync(world, t12));

        // Both are unattended now, each with its last holder — the tombstone suffix of a released name cut off.
        var got = await world.Reader.GetAsync(await world.ScopeAsync("1.1"), ["1.1", "1.2"], [], Ct);
        Assert.Contains("was wk-a (for ctl-a)", got, StringComparison.Ordinal);
        Assert.Contains("was wk-b (for ctl-a)", got, StringComparison.Ordinal);
        Assert.DoesNotContain("~released~", got, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_next_offers_an_unattended_item_as_resume_or_take_over_and_never_in_the_frontier()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.ChildAsync(world, world.PhaseId, "1.2", status: ItemStatus.Ready);
        await Start(world, "1.1", WriteSeed.Orchestrator);
        await WriteSeed.ExpireClaimAsync(world, world.TaskId);
        await WriteSeed.Keeper(fixture).SweepAsync(world.WorkspaceId, Ct);

        var next = await world.Reader.NextAsync(await world.ScopeAsync("run-a"), 10, null, Ct);
        var (resume, frontier) = Split(next, "NEXT  ");

        Assert.StartsWith("RESUME OR TAKE OVER  1 of 1 in progress under run-a, no live lease", resume, StringComparison.Ordinal);
        Assert.Contains("1.1", resume, StringComparison.Ordinal);
        Assert.Contains("last held by orchestrator-a", resume, StringComparison.Ordinal);
        Assert.Contains("work_status(ref:\"1.1\", to:\"in_progress\") — resume or take over", resume, StringComparison.Ordinal);

        Assert.StartsWith("NEXT  2 of 2 ready under run-a", frontier, StringComparison.Ordinal);
        Assert.DoesNotContain("1.1 ", frontier, StringComparison.Ordinal);
        Assert.Contains("1.2", frontier, StringComparison.Ordinal);

        // The brief's NEXT resumes the started item first and says it is a resume, not fresh work.
        var brief = await world.Reader.BriefAsync(await world.ScopeAsync("run-a"), "resume", Ct);
        Assert.Contains(
            "work_status(ref:\"1.1\", to:\"in_progress\") — resume or take over: in progress, last held by orchestrator-a",
            brief,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_claim_by_another_holder_is_a_take_over_and_by_the_same_holder_a_resume()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await Start(world, "1.1", WriteSeed.Orchestrator);
        await WriteSeed.ExpireClaimAsync(world, world.TaskId);
        await WriteSeed.Keeper(fixture).SweepAsync(world.WorkspaceId, Ct);

        var resumed = await Start(world, "1.1", WriteSeed.Orchestrator);
        Assert.False(resumed.Refused, resumed.Text);
        Assert.Contains("resumed by orchestrator-a (lease lapsed", resumed.Text, StringComparison.Ordinal);
        Assert.Equal("claim_resumed", (await WriteSeed.EventKindsAsync(world, world.TaskId))[^2]);

        await WriteSeed.ExpireClaimAsync(world, world.TaskId);
        await WriteSeed.Keeper(fixture).SweepAsync(world.WorkspaceId, Ct);

        var taken = await Start(world, "1.1", WriteSeed.Other);
        Assert.False(taken.Refused, taken.Text);
        Assert.Contains("taken over from orchestrator-a by orchestrator-b", taken.Text, StringComparison.Ordinal);
        Assert.Equal(ItemStatus.InProgress, await world.StatusAsync("1.1"));

        Assert.Equal("claim_taken_over", (await WriteSeed.EventKindsAsync(world, world.TaskId))[^2]);
        var summary = await SummaryAsync(world, "claim_taken_over");
        Assert.StartsWith("1.1 taken over from orchestrator-a by orchestrator-b for 30m (lease lapsed ", summary, StringComparison.Ordinal);

        await using var connection = await fixture.DataSource.OpenConnectionAsync(Ct);
        var previous = await connection.ExecuteScalarAsync<string>(
            "SELECT payload->>'previous_holder' FROM event WHERE workspace_id = @w AND kind = 'claim_taken_over';",
            new { w = world.WorkspaceId });
        Assert.Equal("orchestrator-a", previous);
    }

    [Fact]
    public async Task A_lapsed_item_closes_from_in_progress_in_one_call()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.CriterionAsync(world, world.TaskId, 1, "it works", ticked: true);
        await WriteSeed.VerificationAsync(world, world.TaskId, VerifyRunner.Orchestrator);
        await Start(world, "1.1", WriteSeed.Orchestrator);
        await WriteSeed.ExpireClaimAsync(world, world.TaskId);
        await WriteSeed.Keeper(fixture).SweepAsync(world.WorkspaceId, Ct);

        var closed = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(), Ct);

        Assert.False(closed.Refused, closed.Text);
        Assert.StartsWith("OK  1.1  in_progress → done", closed.Text, StringComparison.Ordinal);
    }

    /// <summary>An item the sweep returned to ready before the upgrade still closes as doc 07 §2 says.</summary>
    [Fact]
    public async Task An_item_returned_to_ready_before_the_upgrade_still_closes_from_ready()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.CriterionAsync(world, world.TaskId, 1, "it works", ticked: true);
        await WriteSeed.VerificationAsync(world, world.TaskId, VerifyRunner.Orchestrator);
        await Start(world, "1.1", WriteSeed.Orchestrator);
        await WriteSeed.ExpireClaimAsync(world, world.TaskId);
        await WriteSeed.Keeper(fixture).SweepAsync(world.WorkspaceId, Ct);
        await WriteSeed.StatusAsync(world, world.TaskId, ItemStatus.Ready);

        var closed = await world.Writer.StatusAsync(
            world.WorkspaceId, "1.1", "done", WriteSeed.Orchestrator, new StatusArgs(), Ct);

        Assert.False(closed.Refused, closed.Text);
        Assert.StartsWith("OK  1.1  ready → done", closed.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Attention_folds_a_runs_lapsed_leases_into_one_line()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await WriteSeed.ChildAsync(world, world.PhaseId, "1.2");
        await WriteSeed.ChildAsync(world, world.PhaseId, "1.3");
        await WriteSeed.SecondRunAsync(world);

        foreach (var reference in new[] { "1.1", "1.2", "1.3" })
        {
            var started = await world.Writer.StatusAsync(
                world.WorkspaceId, reference, "in_progress", WriteSeed.Orchestrator, new StatusArgs(Tree: $"tree-{reference}"), Ct);
            Assert.False(started.Refused, started.Text);
        }

        Assert.False((await Start(world, "9.1", WriteSeed.Other)).Refused);
        await LapseAllAsync(world);
        await WriteSeed.Keeper(fixture).SweepAsync(world.WorkspaceId, Ct);

        var project = await world.Reader.AttentionAsync(await world.ScopeAsync(await ProjectRefAsync(world)), Ct);
        var leases = project.Where(l => l.Rank == AttentionRank.ExpiredClaim).ToList();

        Assert.Equal(2, leases.Count);
        var folded = Assert.Single(leases, l => l.What.StartsWith("3 lapsed leases in run-a, oldest run-a/1.", StringComparison.Ordinal));
        Assert.Equal("work_next(scope:\"run-a\") lists them", folded.Call);
        Assert.EndsWith("to resume or take over the oldest", folded.Or, StringComparison.Ordinal);
        Assert.Single(leases, l => l.What.StartsWith("run-b/9.1 claim by orchestrator-b expired", StringComparison.Ordinal));

        // Unattended items are counted in their run's line, not repeated as stale in-progress.
        Assert.DoesNotContain(project, l => l.Rank == AttentionRank.StaleInProgress);

        var got = await world.Reader.GetAsync(await world.ScopeAsync("1.1"), ["1.1"], [], Ct);
        Assert.Contains("unattended ", got, StringComparison.Ordinal);
        Assert.Contains(", was orchestrator-a", got, StringComparison.Ordinal);
    }

    private static (string Before, string From) Split(string text, string marker)
    {
        var at = text.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0, text);
        return (text[..at], text[at..]);
    }

    private static Task<WriteResult> Start(WriteWorld world, string reference, Actor actor, string? forSession = null)
        => world.Writer.StatusAsync(
            world.WorkspaceId, reference, "in_progress", actor, new StatusArgs(ForSession: forSession), Ct);

    private async Task<string> SummaryAsync(WriteWorld world, string kind)
    {
        await using var db = fixture.NewContext();
        return (await db.Events
            .Where(e => e.WorkspaceId == world.WorkspaceId && e.Kind == kind)
            .OrderByDescending(e => e.Seq)
            .Select(e => e.Summary)
            .FirstAsync(Ct))!;
    }

    private async Task<string> ProjectRefAsync(WriteWorld world)
    {
        await using var db = fixture.NewContext();
        return await db.Items.Where(i => i.Id == world.ProjectId).Select(i => i.Ref).SingleAsync(Ct);
    }

    private async Task LapseAllAsync(WriteWorld world)
    {
        await using var connection = await fixture.DataSource.OpenConnectionAsync(Ct);
        await connection.ExecuteAsync(
            """
            UPDATE claim c SET expires_at = now() - interval '13 minutes'
              FROM item i WHERE i.id = c.item_id AND i.workspace_id = @workspace AND c.released_at IS NULL;
            """,
            new { workspace = world.WorkspaceId });
    }

    private async Task<Actor> ControllerAsync(WriteWorld world, string name)
        => new("controller", ActorRole.Controller) { SessionId = await SessionAsync(world, name, ActorRole.Controller), Session = name };

    private async Task<Guid> SessionAsync(WriteWorld world, string name, ActorRole role)
    {
        await using var db = fixture.NewContext();
        var session = new AgentSession { Id = Guid.CreateVersion7(), WorkspaceId = world.WorkspaceId, Name = name, Role = role };
        db.AgentSessions.Add(session);
        await db.SaveChangesAsync(Ct);
        return session.Id;
    }
}
