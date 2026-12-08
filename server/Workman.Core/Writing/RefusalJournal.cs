using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Workman.Core.Data;
using Workman.Core.Domain;
using Workman.Core.Rendering;

namespace Workman.Core.Writing;

/// <summary>
/// The stable short codes a journalled refusal carries, one per unmet condition (doc 16 §4). A code names the
/// condition, never the caller's text, so <c>work_audit</c> can count them and a payload never echoes an argument.
/// </summary>
public static class RefusalCodes
{
    // work_status: the move itself.
    public const string IllegalMove = "illegal_move";
    public const string Terminal = "terminal";
    public const string SupersededDirect = "superseded_direct";
    public const string ReasonMissing = "reason_missing";
    public const string TargetMissing = "target_missing";
    public const string TargetUnknown = "target_unknown";
    public const string NotReady = "not_ready";
    public const string ClaimHeld = "claim_held";
    public const string HolderUnknown = "holder_unknown";
    public const string DelegationRefused = "delegation_refused";
    public const string FollowUpNotBlocked = "follow_up_not_blocked";
    public const string ForceReasonMissing = "force_reason_missing";
    public const string Constraint = "constraint";

    // work_status: the one-call close's bundle.
    public const string EvidenceWithoutDone = "evidence_without_done";
    public const string WorkerClose = "worker_close";
    public const string VerifyIncomplete = "verify_incomplete";
    public const string VerificationRed = "verification_red";

    // The done guard (doc 07 §3), one per condition.
    public const string CriteriaUnchecked = "criteria_unchecked";
    public const string VerificationMissing = "verification_missing";
    public const string VerificationMismatch = "verification_mismatch";
    public const string ChildrenOpen = "children_open";
    public const string BlockerOpen = "blocker_open";
    public const string CommitMissing = "commit_missing";
    public const string FindingsOpen = "findings_open";
    public const string AnswerMissing = "answer_missing";
    public const string ArrivalMissing = "arrival_missing";

    // Evidence (work_verify, and the bundle).
    public const string ResultLineMissing = "result_line_missing";
    public const string BasisInvalid = "basis_invalid";
    public const string ConfirmationIncomplete = "confirmation_incomplete";
    public const string NotConfirmable = "not_confirmable";
    public const string SourceUnknown = "source_unknown";
    public const string InheritanceUnmet = "inheritance_unmet";

    // work_update.
    public const string NothingToUpdate = "nothing_to_update";
    public const string RevisionConflict = "revision_conflict";
    public const string DateInvalid = "date_invalid";
    public const string DateOrder = "date_order";
    public const string CriteriaUnwritable = "criteria_unwritable";
    public const string NotAProject = "not_a_project";
    public const string RepoUnwritable = "repo_unwritable";
}

/// <summary>
/// doc 16 §4 — a refusal is itself an observation. After the refused write has rolled back, one minimal
/// <c>refused</c> event is written in a transaction of its own: the tool, the item, the actor, role and session, and
/// the reason codes. No copy of the payload. An identical refusal inside <see cref="WindowMinutes"/> of the first
/// adds to <c>refusal_tally</c>, the counter beside it, because the journal itself is append-only.
/// <para>
/// Journalling never changes the answer: a failure here is logged and swallowed, never retried in the caller's path.
/// </para>
/// </summary>
public sealed class RefusalJournal(NpgsqlDataSource dataSource, TimeProvider? clock = null, ILogger? logger = null)
{
    /// <summary>How long after the first of a run of identical refusals the next one is counted on it, not added.</summary>
    public const int WindowMinutes = 10;

    public const string Kind = "refused";

    private readonly WorkmanConnections _connections = new(dataSource);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary>Writes or counts the refusal; returns whether it was recorded. Never throws.</summary>
    public async Task<bool> RecordAsync(
        Guid workspaceId,
        string tool,
        Guid itemId,
        Actor actor,
        IReadOnlyList<string> codes,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await WriteAsync(workspaceId, tool, itemId, actor, codes, cancellationToken);
            return true;
        }
        catch (Exception failure)
        {
            _logger.LogError(
                failure, "Could not journal a refused {Tool} on item {ItemId} ({Codes})", tool, itemId, string.Join(",", codes));
            return false;
        }
    }

    private async Task WriteAsync(
        Guid workspaceId,
        string tool,
        Guid itemId,
        Actor actor,
        IReadOnlyList<string> codes,
        CancellationToken cancellationToken)
    {
        string[] key = [.. codes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var codesJson = JsonSerializer.Serialize(key);
        var now = _clock.GetUtcNow();

        await using var tenant = await _connections.TenantAsync(cancellationToken);
        var (connection, transaction) = tenant;

        // Two identical refusals at once would otherwise both miss the tally and both insert.
        await connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0));",
            new { key = $"refused|{itemId}|{actor.Name}|{tool}|{codesJson}" },
            transaction,
            cancellationToken: cancellationToken));

        const string countSql =
            """
            UPDATE refusal_tally t
               SET count = t.count + 1, last_at = @now
              FROM event e
             WHERE e.seq = t.event_seq
               AND e.workspace_id = @workspace
               AND e.item_id = @item
               AND e.kind = 'refused'
               AND e.actor = @actor
               AND e.payload->>'tool' = @tool
               AND e.payload->'codes' = @codes::jsonb
               AND e.at > @since
               AND t.event_seq = (SELECT max(x.seq) FROM event x
                                  WHERE x.item_id = @item AND x.kind = 'refused' AND x.actor = @actor
                                    AND x.payload->>'tool' = @tool AND x.payload->'codes' = @codes::jsonb);
            """;

        var counted = await connection.ExecuteAsync(new CommandDefinition(
            countSql,
            new
            {
                now,
                workspace = workspaceId,
                item = itemId,
                actor = actor.Name,
                tool,
                codes = codesJson,
                since = now.AddMinutes(-WindowMinutes),
            },
            transaction,
            cancellationToken: cancellationToken));

        if (counted == 0)
        {
            const string insertSql =
                """
                WITH e AS (
                  INSERT INTO event (workspace_id, item_id, actor, role, kind, payload, summary, session_id, at)
                  VALUES (@workspace, @item, @actor, @role::actor_role, 'refused', @payload::jsonb, @summary, @session, @now)
                  RETURNING seq)
                INSERT INTO refusal_tally (event_seq, workspace_id, count, last_at)
                SELECT seq, @workspace, 1, @now FROM e;
                """;

            await connection.ExecuteAsync(new CommandDefinition(
                insertSql,
                new
                {
                    workspace = workspaceId,
                    item = itemId,
                    actor = actor.Name,
                    role = Pg.Label(actor.Role),
                    payload = JsonSerializer.Serialize(new { tool, codes = key }),
                    summary = Summary(tool, key),
                    session = actor.SessionId,
                    now,
                },
                transaction,
                cancellationToken: cancellationToken));
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>The line <c>work_history</c> prints for it: the tool and the codes, never what the caller sent.</summary>
    public static string Summary(string tool, IReadOnlyList<string> codes) => $"{tool}: {string.Join(", ", codes)}";
}
