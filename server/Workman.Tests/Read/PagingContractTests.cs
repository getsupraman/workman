using System.Text.RegularExpressions;
using Dapper;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Workman.Core.Domain;
using Workman.Core.Rendering;
using Workman.Tests.Store;
using Workman.Tests.Write;
using Xunit;
using static Workman.Tests.Store.Tokens;

namespace Workman.Tests.Read;

/// <summary>
/// ops-feedback/5 (doc 16 §5): agenda sections, the attention resource, work_threads and work_search follow one
/// paging contract — the total always printed, a page at most 200, and a truncated list ending with the exact call
/// that returns the next page. Following those calls reaches every row exactly once.
/// </summary>
[Collection(StoreCollection.Name)]
public sealed partial class PagingContractTests(PostgresFixture fixture)
{
    [Fact]
    public async Task An_agenda_section_past_twenty_prints_its_total_and_pages_through_every_row_exactly_once()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await OverdueAsync(world, world.PhaseId, "a", 45);

        await using var server = await ReadServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);
        await using var client = await server.ConnectAsync(ReadServer.WorkerToken, Ct);

        var first = await ReadServer.CallAsync(client, "work_agenda", Agenda("run-a"), Ct);
        Assert.Contains("\nOVERDUE (rows 1–20 of 45)\n", first, StringComparison.Ordinal);
        Assert.DoesNotContain("by run", first, StringComparison.Ordinal);
        Assert.Contains(
            "\n  More: work_agenda(scope:\"run-a\", until:\"2020-01-31\", after:20) for rows 21 on.\n",
            first,
            StringComparison.Ordinal);

        var seen = new List<string>(Refs(first));
        var page = first;
        for (var turn = 0; turn < 5 && AgendaMore().Match(page) is { Success: true } more; turn++)
        {
            page = await ReadServer.CallAsync(client, "work_agenda", Args(more.Groups["args"].Value), Ct);
            Assert.Contains("\nDUE BY 2020-01-31 (0)\n  none\n", page, StringComparison.Ordinal);
            seen.AddRange(Refs(page));
        }

        Assert.Contains("\nOVERDUE (rows 41–45 of 45)\n", page, StringComparison.Ordinal);
        Assert.Equal(Enumerable.Range(1, 45).Select(i => $"a{i:000}"), seen);
    }

    [Fact]
    public async Task An_agenda_limit_past_two_hundred_is_clamped_to_two_hundred_like_search()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await OverdueAsync(world, world.PhaseId, "a", 201);

        await using var server = await ReadServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);
        await using var client = await server.ConnectAsync(ReadServer.WorkerToken, Ct);

        var clamped = await ReadServer.CallAsync(client, "work_agenda", Agenda("run-a", limit: 201), Ct);
        Assert.Contains("\nOVERDUE (rows 1–200 of 201)\n", clamped, StringComparison.Ordinal);
        Assert.Equal(200, Refs(clamped).Count());
        Assert.Contains(
            "\n  More: work_agenda(scope:\"run-a\", until:\"2020-01-31\", limit:200, after:200) for rows 201 on.\n",
            clamped,
            StringComparison.Ordinal);
        var agenda = clamped[..clamped.IndexOf("\n--- attention", StringComparison.Ordinal)];
        Assert.All(agenda.Split('\n'), l => Assert.True(l.Length <= Columns.Width, l));
    }

    [Fact]
    public void A_more_line_past_the_width_budget_keeps_its_call_whole_and_wraps_its_tail()
    {
        var call = $"work_agenda(scope:\"{new string('p', 40)}\", until:\"2020-01-31\", since:\"2020-01-01\", after:20)";
        Assert.Equal([$"  More: {call}", "        for rows 21 on."], Paging.More("  ", call, 20));
        Assert.Equal(["More: work_x(after:20) for rows 21 on."], Paging.More(string.Empty, "work_x(after:20)", 20));
    }

    [Fact]
    public async Task A_truncated_agenda_section_over_two_runs_counts_each_run_and_one_run_or_an_untruncated_one_does_not()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var other = await WriteSeed.SecondRunAsync(world);
        await OverdueAsync(world, world.PhaseId, "a", 25);
        await OverdueAsync(world, (await world.ItemAsync("run-b")).Id, "b", 5);
        await ExecAsync(world, "UPDATE item SET due_on = '2099-01-10' WHERE id IN (@task, @other);",
            new { task = world.TaskId, other });

        var project = (await world.ItemAsync("run-a")).ParentId!.Value;
        var projectRef = (await ItemByIdAsync(world, project)).Ref;
        await using var server = await ReadServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);
        await using var client = await server.ConnectAsync(ReadServer.WorkerToken, Ct);

        var spanning = await ReadServer.CallAsync(client, "work_agenda", Agenda(projectRef, until: "2099-01-31"), Ct);
        Assert.Contains("\nOVERDUE (rows 1–20 of 30)\n  by run  run-a 25 · run-b 5\n", spanning, StringComparison.Ordinal);

        // DUE BY holds 1.1 of run-a and 9.1 of run-b: two runs, but every row is shown.
        Assert.Contains("\nDUE BY 2099-01-31 (2)\n  run-a/1.1  ", spanning, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(spanning, "by run"));

        var oneRun = await ReadServer.CallAsync(client, "work_agenda", Agenda("run-a"), Ct);
        Assert.Contains("\nOVERDUE (rows 1–20 of 25)\n  a001  ", oneRun, StringComparison.Ordinal);
        Assert.DoesNotContain("by run", oneRun, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_attention_resource_pages_with_the_same_contract_and_its_pages_add_up_to_the_whole()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        for (var i = 1; i <= 7; i++)
        {
            await WriteSeed.ChildAsync(world, world.PhaseId, $"1.{i + 1}", status: ItemStatus.Done);
        }

        await using var server = await ReadServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);
        await using var client = await server.ConnectAsync(ReadServer.WorkerToken, Ct);

        var whole = await ReadAsync(client, "work://attention/run-a");
        var all = Warnings(whole).ToList();
        Assert.True(all.Count >= 7, whole);
        Assert.StartsWith($"--- attention ({all.Count}) under run-a ---\n", whole, StringComparison.Ordinal);

        var page = await ReadAsync(client, "work://attention/run-a?limit=3");
        Assert.StartsWith($"--- attention (rows 1–3 of {all.Count}) under run-a ---\n", page, StringComparison.Ordinal);
        Assert.EndsWith(
            "\nMore: read work://attention/run-a?limit=3&after=3 with ReadMcpResourceTool for rows 4 on.",
            page,
            StringComparison.Ordinal);

        var seen = new List<string>(Warnings(page));
        for (var turn = 0; turn < 10 && AttentionMore().Match(page) is { Success: true } more; turn++)
        {
            page = await ReadAsync(client, more.Groups["uri"].Value);
            seen.AddRange(Warnings(page));
        }

        Assert.Equal(all, seen);
        Assert.DoesNotContain("More:", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_attention_resource_pages_past_two_hundred_lines_by_default()
    {
        var lines = Enumerable.Range(1, 450)
            .Select(i => new AttentionLine(AttentionRank.DoneUnverified, $"{i}.1 is done", $"work_verify(ref:\"{i}.1\")"))
            .ToList();

        var first = Attention.Full("run-a", lines);
        Assert.StartsWith("--- attention (rows 1–200 of 450) under run-a ---\n", first, StringComparison.Ordinal);
        Assert.EndsWith(
            "\nMore: read work://attention/run-a?after=200 with ReadMcpResourceTool for rows 201 on.",
            first,
            StringComparison.Ordinal);

        var last = Attention.Full("run-a", lines, Paging.MaxLimit, 400);
        Assert.StartsWith("--- attention (rows 401–450 of 450) under run-a ---\n", last, StringComparison.Ordinal);
        Assert.DoesNotContain("More:", last, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_and_threads_print_the_same_range_and_more_line_and_their_pages_reach_every_row_once()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await using (var db = fixture.NewContext())
        {
            db.Items.AddRange(Enumerable.Range(1, 25).Select(i =>
                Seed.NewItem(world.WorkspaceId, world.PhaseId, "task", $"w{i:00}", 100m + i, $"Wombat burrow {i}")));
            db.Items.AddRange(Enumerable.Range(1, 25).Select(i =>
                Seed.NewItem(world.WorkspaceId, world.PhaseId, "finding", $"F-{i:00}", 200m + i, $"finding {i}")));
            await db.SaveChangesAsync(Ct);
        }

        await using var server = await ReadServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);
        await using var client = await server.ConnectAsync(ReadServer.OrchestratorToken, Ct);

        var search = await ReadServer.CallAsync(
            client, "work_search", new Dictionary<string, object?> { ["q"] = "wombat" }, Ct);
        Assert.StartsWith("SEARCH \"wombat\" — 10 hits, more hits exist (rows 1–10 of 25)\n", search, StringComparison.Ordinal);
        Assert.Contains("\nMore: work_search(q:\"wombat\", after:10) for rows 11 on.", search, StringComparison.Ordinal);

        var threads = await ReadServer.CallAsync(
            client,
            "work_threads",
            new Dictionary<string, object?> { ["scope"] = "run-a", ["include"] = "findings", ["limit"] = 10 },
            Ct);
        Assert.StartsWith("THREADS  rows 1–10 of 25 unclosed under run-a (findings)\n", threads, StringComparison.Ordinal);
        Assert.Contains(
            "\nMore: work_threads(scope:\"run-a\", include:\"findings\", limit:10, after:10) for rows 11 on.",
            threads,
            StringComparison.Ordinal);

        // The same two shapes, whichever view printed them.
        foreach (var text in new[] { search, threads })
        {
            Assert.Matches(@"\(?rows 1–10 of 25", text);
            Assert.Matches(@"(?m)^More: work_\w+\([^)]*after:10\) for rows 11 on\.$", text);
        }

        Assert.Equal(
            Enumerable.Range(1, 25).Select(i => $"w{i:00}").Order(StringComparer.Ordinal),
            (await FollowAsync(client, "work_search", search, WombatRow())).Order(StringComparer.Ordinal));
        Assert.Equal(
            Enumerable.Range(1, 25).Select(i => $"F-{i:00}"),
            await FollowAsync(client, "work_threads", threads, FindingRow()));
    }

    private async Task<List<string>> FollowAsync(McpClient client, string tool, string first, Regex row)
    {
        var seen = new List<string>();
        var page = first;
        for (var turn = 0; turn < 10; turn++)
        {
            foreach (Match hit in row.Matches(page))
            {
                Assert.DoesNotContain(hit.Groups[1].Value, seen);
                seen.Add(hit.Groups[1].Value);
            }

            if (Regex.Match(page, $@"(?m)^More: {tool}\((?<args>[^)]*)\)") is not { Success: true } more)
            {
                break;
            }

            page = await ReadServer.CallAsync(client, tool, Args(more.Groups["args"].Value), Ct);
        }

        return seen;
    }

    private static Dictionary<string, object?> Agenda(string scope, string until = "2020-01-31", int? limit = null)
    {
        var args = new Dictionary<string, object?> { ["scope"] = scope, ["until"] = until };
        if (limit is { } l)
        {
            args["limit"] = l;
        }

        return args;
    }

    /// <summary><paramref name="count"/> open tasks under <paramref name="parentId"/>, due on distinct days from 2019-01-02.</summary>
    private async Task OverdueAsync(WriteWorld world, Guid parentId, string prefix, int count)
    {
        await using (var db = fixture.NewContext())
        {
            db.Items.AddRange(Enumerable.Range(1, count).Select(i =>
                Seed.NewItem(world.WorkspaceId, parentId, "task", $"{prefix}{i:000}", 500m + i, $"dated {prefix}{i}")));
            await db.SaveChangesAsync(Ct);
        }

        await ExecAsync(world,
            "UPDATE item SET due_on = DATE '2019-01-01' + (substring(ref from 2)::int) WHERE workspace_id = @ws AND ref ~ @pattern;",
            new { ws = world.WorkspaceId, pattern = $"^{prefix}[0-9]{{3}}$" });

        // Opened long ago, so none of them also became actionable today.
        await ExecAsync(world, "UPDATE item SET opened_at = '2018-01-01T00:00:00Z' WHERE workspace_id = @ws;",
            new { ws = world.WorkspaceId });
    }

    private async Task<Item> ItemByIdAsync(WriteWorld world, Guid id)
    {
        await using var db = fixture.NewContext();
        return db.Items.Single(i => i.Id == id);
    }

    private static async Task ExecAsync(WriteWorld world, string sql, object parameters)
    {
        await using var connection = await world.Fixture.DataSource.OpenConnectionAsync(Ct);
        await connection.ExecuteAsync(sql, parameters);
    }

    private static async Task<string> ReadAsync(McpClient client, string uri)
    {
        var read = await client.ReadResourceAsync(uri, cancellationToken: Ct);
        return string.Join("\n", read.Contents.OfType<TextResourceContents>().Select(c => c.Text));
    }

    private static IEnumerable<string> Refs(string agenda)
        => AgendaRow().Matches(agenda).Select(m => m.Groups[1].Value);

    private static IEnumerable<string> Warnings(string attention)
        => attention.Split('\n').Where(l => l.StartsWith('⚠'));

    private static Dictionary<string, object?> Args(string text)
        => ArgPair().Matches(text).ToDictionary(
            m => m.Groups["name"].Value,
            m => m.Groups["text"].Success ? m.Groups["text"].Value : (object?)int.Parse(m.Groups["number"].Value));

    [GeneratedRegex(@"(?m)^  (a\d{3})  ")]
    private static partial Regex AgendaRow();

    [GeneratedRegex(@"(?m)^  More: work_agenda\((?<args>[^)]*)\)")]
    private static partial Regex AgendaMore();

    [GeneratedRegex(@"(?m)^More: read (?<uri>\S+) with ReadMcpResourceTool")]
    private static partial Regex AttentionMore();

    [GeneratedRegex(@"(?m)^(w\d\d)\s")]
    private static partial Regex WombatRow();

    [GeneratedRegex(@"(?m)^(F-\d\d)\s+find")]
    private static partial Regex FindingRow();

    [GeneratedRegex(@"(?<name>\w+):(?:""(?<text>[^""]*)""|(?<number>\d+))")]
    private static partial Regex ArgPair();
}
