using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using Workman.Core.Domain;
using Workman.Tests.App;
using Workman.Tests.App.V1;
using Workman.Tests.Read;
using Workman.Tests.Store;
using Workman.Tests.Write;
using Xunit;
using static Workman.Tests.Store.Tokens;

namespace Workman.Tests.AgentImport;

/// <summary>
/// work_import is hidden, not refused: [Authorize] removes a tool from tools/list. So the grant is
/// proven twice — the tool appears for a granted session, and every other session's tools/list is
/// the exact bytes it was before the tool existed.
/// </summary>
[Collection(StoreCollection.Name)]
public sealed class ImportVisibilityTests(PostgresFixture fixture)
{
    /// <summary>
    /// SHA-256 of the serialized tools/list per profile without work_import: dc388f4's list, with
    /// work_search no longer promising doc hits and work_note's <c>to</c> no longer offering a selector;
    /// the orchestrator list re-pinned when seven orchestrator-only descriptions were trimmed to make
    /// room for work_session (hidden here, listed only with X-Workman-Client); both re-pinned when
    /// work_brief's scope stopped promising the busiest run, which several projects now answer with a
    /// list (bare-brief); both re-pinned when work_brief's for: named gate and stopped falling back
    /// to resume for anything else (brief-variants); both re-pinned when work_search gained scope and
    /// searched assumptions, rules and notes, with work_history's reach line trimmed to pay for it
    /// (search-scope); both re-pinned when work_brief, work_get, work_threads and work_status lost
    /// the sentences that restated the server instructions or a sibling line (tool-budget); the orchestrator list re-pinned
    /// when work_create's ref named the project/backlog rule (readable-refs); the orchestrator list re-pinned when
    /// work_update gained unbind and take (repo-move); the orchestrator list re-pinned when work_constrain's scope said an
    /// unscoped rule binds every project (rule-scope); the orchestrator list re-pinned when work_create/work_update gained
    /// due and not_before (deadlines/2), +69 tokens on the granted list; both re-pinned when work_agenda joined every
    /// profile (deadlines/4), +256 tokens on the granted list; the orchestrator list re-pinned when work_create named the
    /// wait kind (deadlines/3); the orchestrator list re-pinned when work_status gained verify and criteria, the
    /// one-call close (mcp-fit/3), +208 tokens on the granted list; the worker list did not move; both re-pinned when
    /// work_verify gained confirmed_by and quote, a confirmation by a person, and work_create/work_update and the
    /// one-call close's verify gained verify_manual and the confirmation form (mcp-fit/4), +108 tokens on the granted list; both
    /// re-pinned when work_note gained acknowledge and kind/body became optional, its text trimmed to pay for it (mcp-fit/5), -6; the orchestrator list re-pinned when work_status gained lease and
    /// for_session, a claim for a named session, its text trimmed to pay for it (mcp-fit/6), +19; both re-pinned when
    /// work_verify gained basis, reason and by, and the one-call close's verify the same three (ops-feedback/3), +95;
    /// both re-pinned when work_agenda gained limit and after and work_search gained after, one paging contract
    /// (ops-feedback/5), +36; the orchestrator list re-pinned when work_status gained follow_up, a blocked item's chase
    /// date (ops-feedback/7), +25.
    /// Both are hashed sorted by name with LF line endings, so every host and checkout pins the same bytes.
    /// </summary>
    private const string WorkerList = "cb6174259524640c95717537b246486e78b574585536bfb44aaf584dc20e9c07";
    private const string OrchestratorList = "bedc5e955158d9a40fa6238a56d075f776fdb54f4d6287c34ea3e6148de64420";
    private const string ControllerList = OrchestratorList;

    [Fact]
    public async Task Tools_list_without_the_import_grant_is_byte_identical_to_before_the_tool()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await using var server = await AppServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);

        var (_, orchestrator) = await MintAsync(server, ReadServer.ControllerToken, new { name = "aw-plain-o", role = "orchestrator" });
        var (_, controller) = await MintAsync(server, ReadServer.ControllerToken, new { name = "aw-plain-c", role = "controller" });
        var (_, worker) = await MintAsync(server, ReadServer.ControllerToken, new { name = "aw-plain-w", role = "worker" });

        var seen = new List<string>();
        foreach (var (label, token, pinned) in new[]
                 {
                     ("minted worker", Token(worker), WorkerList),
                     ("minted orchestrator", Token(orchestrator), OrchestratorList),
                     ("minted controller", Token(controller), ControllerList),
                 })
        {
            await using var client = await server.ConnectAsync(token, Ct);
            var (hash, names) = await ListAsync(client);
            Assert.DoesNotContain("work_import", names);
            if (hash != pinned)
            {
                seen.Add($"{label} {hash}");
                var tools = await client.ListToolsAsync(cancellationToken: Ct);
                seen.AddRange(tools.Select(t => $"  {t.Name} {Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(t.ProtocolTool))))[..12]} {JsonSerializer.Serialize(t.ProtocolTool).Length}"));
            }
        }

        Assert.True(seen.Count == 0, string.Join("\n", seen));
    }

    [Fact]
    public async Task A_session_minted_with_the_import_grant_lists_work_import_and_its_imports_journal_under_it()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        var project = await BindAsync(world);
        await using var server = await AppServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);

        var (status, minted) = await MintAsync(
            server, ReadServer.ControllerToken, new { name = "aw-import", role = "orchestrator", grants = new[] { "import" } });
        Assert.Equal(HttpStatusCode.Created, status);

        await using var client = await server.ConnectAsync(Token(minted), Ct);
        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        var import = Assert.Single(tools, t => t.Name == "work_import");

        // A ratchet, by the budget test's measure (chars / 4): 538 for the tool, 7745 for the granted list (7720 before ops-feedback/7 added work_status follow_up; 7684 before ops-feedback/5 added work_agenda limit and after and work_search after; 7589 before ops-feedback/3 added work_verify and verify basis, reason and by; 7570 before mcp-fit/6 added work_status lease and for_session; 7576 before mcp-fit/5 added work_note acknowledge; 7468 before mcp-fit/4 added work_verify confirmed_by and quote and verify_manual; 7260 before mcp-fit/3 added work_status verify and criteria; 7175 before mcp-fit/2 added history beforeSeq, search and threads paging; 7174 before work_create named the wait kind, deadlines/3; 6918 before deadlines/4, 6849 before deadlines/2).
        var cost = (JsonSerializer.Serialize(import.ProtocolTool).Replace("\\r\\n", "\\n", StringComparison.Ordinal).Length + 3) / 4;
        var total = (JsonSerializer.Serialize(tools.Where(t => t.Name.StartsWith("work_", StringComparison.Ordinal)).Select(t => t.ProtocolTool)).Replace("\\r\\n", "\\n", StringComparison.Ordinal).Length + 3) / 4;
        Assert.True(cost <= 540 && total <= 7745, $"work_import costs {cost} tokens in tools/list; the granted session's work_* list {total}");

        var text = await ReadServer.CallAsync(client, "work_import", new Dictionary<string, object?>
        {
            ["project"] = project,
            ["items"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["source"] = new Dictionary<string, object?> { ["path"] = "TODO.md", ["anchor"] = "L3" },
                    ["kind"] = "followup",
                    ["title"] = "Wire the importer",
                    ["ref"] = "todo-1",
                    ["why"] = "nothing in server/ calls it yet",
                },
            },
        }, Ct);
        Assert.StartsWith($"OK  project {project} — 1 created", text, StringComparison.Ordinal);

        await using var db = fixture.NewContext();
        var sessionId = minted.GetProperty("sessionId").GetGuid();
        var item = await db.Items.SingleAsync(i => i.WorkspaceId == world.WorkspaceId && i.Ref == "todo-1", Ct);
        var journal = await db.Events.SingleAsync(e => e.ItemId == item.Id && e.Kind == "import", Ct);
        Assert.Equal(sessionId, journal.SessionId);
        Assert.Equal(ActorRole.Orchestrator, journal.Role);

        var record = await db.ImportRecords.SingleAsync(r => r.ItemId == item.Id, Ct);
        Assert.Equal("aw-import", record.ImportedBy);
        Assert.Equal(sessionId, record.SessionId);

        var page = await V1Http.GetAsync(V1Http.Bearer(server, ReadServer.ControllerToken), $"/api/v1/items/{item.Id}");
        var imported = page.GetProperty("imported");
        Assert.Equal("TODO.md", imported.GetProperty("path").GetString());
        Assert.Equal("L3", imported.GetProperty("anchor").GetString());
        Assert.Equal("nothing in server/ calls it yet", imported.GetProperty("why").GetString());
        Assert.Equal("aw-import", imported.GetProperty("session").GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_minted_controller_with_the_grant_lists_it_and_a_static_controller_never_does()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await using var server = await AppServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);

        var (_, minted) = await MintAsync(
            server, ReadServer.ControllerToken, new { name = "aw-import-c", role = "controller", grants = new[] { "import" } });

        await using var granted = await server.ConnectAsync(Token(minted), Ct);
        await using var plain = await server.ConnectAsync(ReadServer.ControllerToken, Ct);

        Assert.Contains("work_import", (await ListAsync(granted)).Names);
        Assert.DoesNotContain("work_import", (await ListAsync(plain)).Names);
    }

    [Fact]
    public async Task The_grant_needs_an_orchestrator_minter_an_orchestrator_role_and_a_known_name()
    {
        var world = await WriteSeed.CreateAsync(fixture);
        await using var server = await AppServer.StartAsync(fixture.ConnectionString, world.Slug, Ct);

        var rows = await SessionRows.BeforeAsync(
            fixture, world.WorkspaceId, server.BaseAddress, ReadServer.WorkerToken, ReadServer.OrchestratorToken);
        var (byWorker, _) = await MintAsync(
            server, ReadServer.WorkerToken, new { name = "aw-g1", role = "worker", grants = new[] { "import" } });
        Assert.Equal(HttpStatusCode.Forbidden, byWorker);

        var (forWorker, body) = await MintAsync(
            server, ReadServer.OrchestratorToken, new { name = "aw-g2", role = "worker", grants = new[] { "import" } });
        Assert.Equal(HttpStatusCode.BadRequest, forWorker);
        Assert.Contains("role orchestrator or controller", body.GetProperty("error").GetString(), StringComparison.Ordinal);

        var (unknown, _) = await MintAsync(
            server, ReadServer.OrchestratorToken, new { name = "aw-g3", role = "orchestrator", grants = new[] { "admin" } });
        Assert.Equal(HttpStatusCode.BadRequest, unknown);

        await rows.AssertNoneNewAsync();
    }

    private async Task<string> BindAsync(WriteWorld world)
    {
        await using var db = fixture.NewContext();
        var project = (await db.Items.SingleAsync(i => i.Id == world.ProjectId, Ct)).Ref;
        var bound = await world.Writer.UpdateAsync(
            world.WorkspaceId,
            WriteSeed.Orchestrator,
            project,
            new Workman.Core.Writing.UpdateArgs(Repo: new Workman.Core.Writing.RepoArg($"https://github.com/acme/v-{world.WorkspaceId:n}")),
            Ct);
        Assert.False(bound.Refused, bound.Text);
        return project;
    }

    internal static async Task<(string Hash, IReadOnlyList<string> Names)> ListAsync(McpClient client)
    {
        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        // tools/list order is not stable across hosts, and a CRLF checkout puts \r\n into the raw-string descriptions.
        var payload = JsonSerializer.Serialize(tools.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => t.ProtocolTool))
            .Replace("\\r\\n", "\\n", StringComparison.Ordinal);
        return (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload))), [.. tools.Select(t => t.Name)]);
    }

    internal static async Task<(HttpStatusCode Status, JsonElement Body)> MintAsync(AppServer server, string token, object body)
    {
        var client = server.NewClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.PostAsync("/api/agent-sessions", AppServer.Json(body), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    internal static string Token(JsonElement minted) => minted.GetProperty("token").GetString()!;
}
