using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;
using Workman.Core.Data;
using Workman.Core.Domain;
using Workman.Core.Queries;
using Workman.Core.Rendering;

namespace Workman.Core.Writing;

/// <summary>
/// One write and what the caller should read next. <see cref="Refused"/> is carried rather than
/// thrown because a refusal is the product (doc 06 §6): it is a value with a route, exactly as
/// <c>ScopeResult</c> makes a missing scope a value rather than an exception.
/// </summary>
public sealed record WriteResult(string Text, bool Refused)
{
    /// <summary>The item a refusal reached, when it got that far; null on a refusal that never bound to one.</summary>
    public Guid? RefusedItem { get; init; }

    /// <summary>The refusal's unmet conditions as <see cref="RefusalCodes"/>, for the journal (doc 16 §4); never in <see cref="Text"/>.</summary>
    public IReadOnlyList<string> ReasonCodes { get; init; } = [];

    public static WriteResult Ok(string text) => new(text, false);

    public static WriteResult No(string text) => new(text, true);

    /// <summary>A refusal that reached <paramref name="item"/>: journalled with its codes after the refused write is gone.</summary>
    public static WriteResult No(string text, Guid item, params IReadOnlyList<string> codes)
        => new(text, true) { RefusedItem = item, ReasonCodes = codes };
}

/// <summary>Everything <c>work_status</c> takes besides the ref and the move.</summary>
/// <param name="Verify">The one-call close: a verification written in the same transaction as <c>done</c>.</param>
/// <param name="Criteria">The one-call close: criterion ticks written in the same transaction as <c>done</c>.</param>
/// <param name="FollowUp">doc 16 §7: the chase date of a <c>blocked</c> move, a day or an instant as <c>due</c> is written.</param>
public sealed record StatusArgs(
    string? Reason = null,
    string? Target = null,
    string? Resolution = null,
    string? Commit = null,
    bool Force = false,
    string? Tree = null,
    VerifyArg? Verify = null,
    CriterionArg[]? Criteria = null,
    int? Lease = null,
    string? ForSession = null,
    string? FollowUp = null)
{
    /// <summary>Whether the call sets a lease or claims for another session: an orchestrator's, for in_progress only (mcp-fit/6).</summary>
    public bool Delegates => Lease is not null || !string.IsNullOrWhiteSpace(ForSession);

    /// <summary>The session named by <see cref="ForSession"/>, resolved inside the move's transaction.</summary>
    internal Actor? Holder { get; init; }

    /// <summary>Whether the call carries its own evidence, which is what makes <c>done</c> reachable from open or ready.</summary>
    public bool Bundled => Verify is not null || Criteria is { Length: > 0 };
}

/// <summary>The verification <c>work_status(to:"done")</c> records before its guard runs, as <c>work_verify</c> would.</summary>
public sealed record VerifyArg(
    [property: JsonPropertyName("command")] string? Command = null,
    [property: JsonPropertyName("result_line")] string? ResultLine = null,
    [property: JsonPropertyName("passed")] bool? Passed = null,
    [property: JsonPropertyName("red_check")] string? RedCheck = null,
    [property: JsonPropertyName("confirmed_by")] string? ConfirmedBy = null,
    [property: JsonPropertyName("quote")] string? Quote = null,
    [property: JsonPropertyName("basis")] string? Basis = null,
    [property: JsonPropertyName("reason")] string? Reason = null,
    [property: JsonPropertyName("by")] string? By = null)
{
    /// <summary>
    /// The confirmation form, <c>{confirmed_by, quote}</c> or <c>basis:"confirmed"</c>, instead of a command's run
    /// (mcp-fit/4).
    /// </summary>
    [JsonIgnore]
    public bool Confirmation => !string.IsNullOrWhiteSpace(ConfirmedBy) || !string.IsNullOrWhiteSpace(Quote)
                                || WorkWriter.NamesBasis(Basis, EvidenceBasis.Confirmed);

    /// <summary>The inherited form, <c>{basis:"inherited", by, reason}</c> (doc 16 §3).</summary>
    [JsonIgnore]
    public bool Inheritance => WorkWriter.NamesBasis(Basis, EvidenceBasis.Inherited);

    /// <summary>The substitute form, <c>{basis:"substitute", command, result_line, passed, reason}</c> (doc 16 §3).</summary>
    [JsonIgnore]
    public bool Substitution => WorkWriter.NamesBasis(Basis, EvidenceBasis.Substitute);
}

/// <summary>
/// The write side. It lives in <c>Workman.Core</c> beside the renderers for the same reason they
/// do: the guards are domain logic and the MCP tools are a thin transport over them, so every rule
/// here is testable against a real database without a web host.
/// <para>
/// What Postgres already refuses is <b>not</b> re-implemented (doc 07 §1): duplicate refs, blocks
/// cycles, resolution without done, two live write-claims on one tree and an edited event are
/// constraints, and this layer catches the <see cref="PostgresException"/> and surfaces its message.
/// </para>
/// </summary>
public sealed partial class WorkWriter(
    NpgsqlDataSource dataSource,
    BoardQueries board,
    Housekeeping housekeeping,
    RefusalJournal? journal = null)
{
    private readonly WorkmanConnections _connections = new(dataSource);

    private readonly RefusalJournal _journal = journal ?? new RefusalJournal(dataSource);

    /// <summary>A refusal's text and the codes of what it found unmet, before it becomes a <see cref="WriteResult"/>.</summary>
    private sealed record Refused(string Text, IReadOnlyList<string> Codes)
    {
        public WriteResult For(Guid item) => WriteResult.No(Text, item, Codes);
    }

    private static Refused? Coded(string? text, params IReadOnlyList<string> codes) => text is null ? null : new(text, codes);

    /// <summary>The codes of every unmet condition, once each, in the order the guard found them.</summary>
    private static IReadOnlyList<string> CodesOf(IEnumerable<Unmet> unmet)
        => [.. unmet.Select(u => u.Code).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// doc 16 §4: a refusal that reached an item is journalled after the refused write is gone — in a transaction of its
    /// own, by <see cref="RefusalJournal"/>, which never throws — and the caller gets the refusal exactly as it was.
    /// </summary>
    private async Task<WriteResult> JournalledAsync(
        string tool,
        Guid workspaceId,
        Actor actor,
        Task<WriteResult> write,
        CancellationToken cancellationToken)
    {
        var result = await write;

        if (result is { Refused: true, RefusedItem: { } item, ReasonCodes.Count: > 0 })
        {
            await _journal.RecordAsync(workspaceId, tool, item, actor, result.ReasonCodes, cancellationToken);
        }

        return result;
    }

    /// <summary>doc 07 §5 — 30 minutes unless <c>workspace.settings</c> says otherwise.</summary>
    internal const int DefaultTtlMinutes = 30;

    private sealed record ItemRow(
        Guid Id,
        Guid WorkspaceId,
        string Ref,
        string Kind,
        string Title,
        string? Intent,
        ItemStatus Status,
        string? VerifyCmd,
        Guid? ParentId,
        Guid? RefScopeId,
        int Revision,
        bool RequiresVerify,
        bool RequiresCommit,
        bool RequiresCriteria,
        DateTimeOffset? StartedAt,
        bool VerifyManual,
        DateTimeOffset OpenedAt);

    private sealed record VerificationFactRow(
        bool Passed,
        string? Command,
        VerifyRunner RunBy,
        string? ConfirmedBy,
        EvidenceBasis Basis,
        string? Reason,
        Guid? InheritedFrom);

    private sealed record ClaimHolder(
        Guid ItemId,
        string AgentName,
        string SerializationKey,
        DateTimeOffset ExpiresAt,
        DateTimeOffset HeartbeatAt,
        string ItemRef,
        string QualifiedRef,
        Guid? SessionId,
        Guid? HolderUserId,
        string Holder,
        Guid? ClaimedBySessionId,
        string? ClaimedBy);

    /// <summary>
    /// doc 07 §2 and §3. The transition table decides what is reachable, the five conditions decide
    /// whether <c>done</c> is earned, and <c>force</c> is named in the refusal rather than hidden
    /// behind it — an escape hatch that is hidden gets worked around, one that leaves a mark gets
    /// used honestly.
    /// </summary>
    public Task<WriteResult> StatusAsync(
        Guid workspaceId,
        string? reference,
        string? to,
        Actor actor,
        StatusArgs args,
        CancellationToken cancellationToken = default)
        => JournalledAsync(
            "work_status", workspaceId, actor, StatusCoreAsync(workspaceId, reference, to, actor, args, cancellationToken),
            cancellationToken);

    private async Task<WriteResult> StatusCoreAsync(
        Guid workspaceId,
        string? reference,
        string? to,
        Actor actor,
        StatusArgs args,
        CancellationToken cancellationToken)
    {
        await housekeeping.SweepAsync(workspaceId, cancellationToken);

        if (!Transitions.TryParse(to, out var move))
        {
            return WriteResult.No(Refusal.Blocked(
                $"work_status({reference ?? "?"} → \"{to}\") — \"{to}\" is not a move.",
                "to: takes one of the moves doc 07 §2 draws",
                $"work_status(ref:\"{reference}\", to:\"in_progress\") — also ready, blocked, "
                + "review, done, cancelled, deferred"));
        }

        var (scope, unresolved) = await ResolveAsync(workspaceId, reference, cancellationToken);
        if (scope is null)
        {
            return WriteResult.No(unresolved!);
        }

        if (BundleRefusal(scope.Ref, move, actor, args) is { } unbundled)
        {
            return unbundled.For(scope.Id);
        }

        if (DelegationRefusal(scope.Ref, move, actor, args) is { } undelegated)
        {
            return WriteResult.No(undelegated, scope.Id, RefusalCodes.DelegationRefused);
        }

        var (followUp, unfollowed) = FollowUpOf(scope.Ref, move, args);
        if (unfollowed is not null)
        {
            return unfollowed.For(scope.Id);
        }

        await using var tenant = await _connections.TenantAsync(cancellationToken);
        var (connection, transaction) = tenant;

        var item = await LoadAsync(connection, transaction, scope.Id, cancellationToken);

        try
        {
            return await TransitionAsync(connection, transaction, item, move, actor, args, followUp, cancellationToken);
        }
        catch (PostgresException refused)
        {
            await transaction.RollbackAsync(cancellationToken);
            return WriteResult.No(
                await SchemaRefusalAsync(connection, item, to!, actor, args, refused, cancellationToken),
                item.Id,
                refused.ConstraintName is "claim_one_live_per_item" or "claim_one_writer_per_tree" or "claim_one_session_per_tree"
                    ? RefusalCodes.ClaimHeld
                    : RefusalCodes.Constraint);
        }
    }

    /// <summary>
    /// The one-call close, refused before anything is opened: evidence only travels with <c>done</c>,
    /// a worker never closes (its <c>work_verify</c> is its route), and the verification carries what
    /// <c>work_verify</c> would need — the command, the line it printed and whether it passed.
    /// </summary>
    private static Refused? BundleRefusal(string reference, Move move, Actor actor, StatusArgs args)
    {
        if (!args.Bundled)
        {
            return null;
        }

        if (move != Move.Done)
        {
            return Coded(Refusal.Blocked(
                $"work_status({reference} → {Transitions.Name(move)}) with verify or criteria.",
                "verify and criteria only travel with to:\"done\" — they are the evidence of the close",
                $"work_status(ref:\"{reference}\", to:\"{Transitions.Name(move)}\") without them",
                $"work_verify(ref:\"{reference}\", command:\"…\", result_line:\"…\") or "
                + $"work_update(ref:\"{reference}\", criteria:[…]) to record evidence on its own"),
                RefusalCodes.EvidenceWithoutDone);
        }

        if (actor.Role == ActorRole.Worker)
        {
            return Coded(Refusal.Blocked(
                $"work_status({reference} → done) with verify from a worker.",
                "a worker cannot close: its evidence is recorded as a worker's and closing is the "
                + "orchestrator's call",
                $"work_verify(ref:\"{reference}\", command:\"…\", result_line:\"…\") then "
                + $"work_report(ref:\"{reference}\", status:\"done\", …) and hand back"),
                RefusalCodes.WorkerClose);
        }

        var unmet = new List<Unmet>();
        var example = $"work_status(ref:\"{reference}\", to:\"done\", verify:{{command:\"<verify_cmd>\", "
                      + "result_line:\"Passed! 187/187\", passed:true}, …)";

        if (args.Verify is { } shaped
            && BasisRefusal(
                $"work_status({reference} → done)", reference, actor, shaped.Basis, shaped.Confirmation
                    && !(string.IsNullOrWhiteSpace(shaped.ConfirmedBy) && string.IsNullOrWhiteSpace(shaped.Quote)),
                shaped.Command, shaped.ResultLine, shaped.Passed is not null, shaped.Reason, shaped.By, bundled: true)
                is { } misshapen)
        {
            return Coded(misshapen, RefusalCodes.BasisInvalid);
        }

        if (args.Verify is { Inheritance: true } or { Substitution: true, Passed: not null })
        {
            return null;
        }

        if (args.Verify is { Confirmation: true } confirmation)
        {
            return Coded(ConfirmationShapeRefusal(
                $"work_status({reference} → done) with an incomplete confirmation. Nothing was written.",
                $"work_status(ref:\"{reference}\", to:\"done\", verify:{{confirmed_by:\"<person>\", quote:\"<their words>\"}}, …)",
                actor,
                confirmation.ConfirmedBy,
                confirmation.Quote,
                confirmation.Command,
                confirmation.ResultLine,
                confirmation.Passed is not null),
                RefusalCodes.ConfirmationIncomplete);
        }

        if (args.Verify is { } verify)
        {
            if (string.IsNullOrWhiteSpace(verify.Command))
            {
                unmet.Add(new Unmet("verify.command is missing — the guard compares it with the item's verify_cmd", example));
            }

            if (string.IsNullOrWhiteSpace(verify.ResultLine))
            {
                unmet.Add(new Unmet(
                    "verify.result_line is missing — it is the line the command actually printed, never an exit code",
                    example));
            }

            if (verify.Passed is null)
            {
                unmet.Add(new Unmet("verify.passed is missing — say whether the run was green", example));
            }
        }

        return unmet.Count == 0
            ? null
            : Coded(
                Refusal.Blocked($"work_status({reference} → done) with an incomplete verify. Nothing was written.", unmet),
                RefusalCodes.VerifyIncomplete);
    }

    /// <summary>
    /// The bundle's own conditions, beside the five: a red run recorded in this call, or one that ran
    /// a different command, is not the evidence of this close even if an older green run exists.
    /// </summary>
    private static IReadOnlyList<Unmet> BundleUnmet(ItemRow item, StatusArgs args)
    {
        if (args.Verify is not { } verify || verify.Confirmation || verify.Inheritance)
        {
            return [];
        }

        var unmet = new List<Unmet>();
        var route = $"work_status(ref:\"{item.Ref}\", to:\"done\", verify:{{command:\""
                    + $"{(string.IsNullOrWhiteSpace(item.VerifyCmd) ? "…" : item.VerifyCmd)}\", "
                    + "result_line:\"…\", passed:true}, …) once it is green";

        if (verify.Passed is false)
        {
            unmet.Add(new Unmet($"the verification in this call did not pass: \"{Glyph.Flat(verify.ResultLine)}\"", route)
            {
                Code = RefusalCodes.VerificationRed,
            });
        }

        // A substitute says so instead (doc 16 §3): only a planned run must be this item's verify_cmd.
        if (item.VerifyCmd is { Length: > 0 } expected
            && !verify.Substitution
            && !string.Equals(Glyph.Flat(verify.Command), Glyph.Flat(expected), StringComparison.OrdinalIgnoreCase))
        {
            unmet.Add(new Unmet(
                $"the verification in this call ran \"{Glyph.Flat(verify.Command)}\", not this item's "
                + $"verify_cmd \"{Glyph.Flat(expected)}\"",
                route) { Code = RefusalCodes.VerificationMismatch });
        }

        return unmet;
    }

    /// <summary>
    /// The one-call close's writes, through the same steps <c>work_update</c> and <c>work_verify</c>
    /// take, inside the move's transaction and before its guard. A refusal from here returns before
    /// the commit, so the transaction rolls back with nothing written.
    /// </summary>
    private async Task<Refused?> WriteBundleAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        Actor actor,
        StatusArgs args,
        CancellationToken cancellationToken)
    {
        if (args.Criteria is { Length: > 0 } criteria)
        {
            var unwritable = await CriteriaRefusalAsync(
                connection, transaction, item, criteria, cancellationToken, "work_status");
            if (unwritable is not null)
            {
                return Coded(unwritable, RefusalCodes.CriteriaUnwritable);
            }

            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE item SET revision = revision + 1 WHERE id = @id;",
                new { id = item.Id },
                transaction,
                cancellationToken: cancellationToken));

            var touched = await PatchCriteriaAsync(connection, transaction, item.Id, criteria, cancellationToken);

            await EventAsync(
                connection, transaction, item.WorkspaceId, item.Id, actor, "updated",
                $"{item.Ref} updated, {touched} criterion(s)",
                new { fields = Array.Empty<string>(), criteria = touched },
                cancellationToken);
        }

        if (args.Verify is { Confirmation: true } confirmation)
        {
            if (ConfirmableRefusal(item, "work_status") is { } unconfirmable)
            {
                return Coded(unconfirmable, RefusalCodes.NotConfirmable);
            }

            await RecordConfirmationAsync(
                connection, transaction, item, actor, confirmation.ConfirmedBy!, confirmation.Quote!, cancellationToken);
        }
        else if (args.Verify is { Inheritance: true } inheritance)
        {
            var (source, unresolved) = await ResolveAsync(item.WorkspaceId, inheritance.By, cancellationToken);
            if (source is null)
            {
                return Coded(unresolved, RefusalCodes.SourceUnknown);
            }

            if (await InheritanceRefusalAsync(connection, transaction, item, source, "work_status", cancellationToken) is { } refused)
            {
                return Coded(refused, RefusalCodes.InheritanceUnmet);
            }

            await RecordInheritanceAsync(
                connection, transaction, item, actor, source.Id, source.QualifiedRef ?? source.Ref, inheritance.Reason!,
                cancellationToken);
        }
        else if (args.Verify is { } verify)
        {
            await RecordVerificationAsync(
                connection, transaction, item, actor, actor.RunnerFor(null), verify.Command, verify.ResultLine!,
                verify.Passed!.Value, null, verify.RedCheck, cancellationToken,
                verify.Substitution ? EvidenceBasis.Substitute : EvidenceBasis.Planned, verify.Reason);
        }

        return null;
    }

    /// <summary>
    /// The guards read before anything is written, but a concurrent writer can still take the slot
    /// between the read and the insert — and then the index says no. That answer is re-read as the
    /// same refusal the guard would have given, holder and all, because a schema message naming an
    /// index is a problem without a route (doc 04 §3).
    /// </summary>
    private async Task<string> SchemaRefusalAsync(
        NpgsqlConnection connection,
        ItemRow item,
        string to,
        Actor actor,
        StatusArgs args,
        PostgresException refused,
        CancellationToken cancellationToken)
    {
        if (refused.ConstraintName is "claim_one_live_per_item" or "claim_one_writer_per_tree"
            or "claim_one_session_per_tree")
        {
            await using var reread = await _connections.BeginTenantAsync(connection, cancellationToken);
            var held = await ClaimRefusalAsync(connection, reread, item, actor, args, cancellationToken);
            if (held is not null)
            {
                return held;
            }
        }

        return FromPostgres(refused, $"work_status(ref:\"{item.Ref}\", to:\"{to.Trim()}\")");
    }

    private async Task<WriteResult> TransitionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        Move move,
        Actor actor,
        StatusArgs args,
        DateValue? followUp,
        CancellationToken cancellationToken)
    {
        var started = item.StartedAt is not null;
        if (!Transitions.Legal(item.Status, move, item.Kind, started, args.Bundled))
        {
            return WriteResult.No(
                Transitions.Refuse(item.Ref, item.Status, move, item.Kind, started),
                item.Id,
                move == Move.Superseded ? RefusalCodes.SupersededDirect
                : Transitions.IsTerminal(item.Status) ? RefusalCodes.Terminal
                : RefusalCodes.IllegalMove);
        }

        if (move == Move.Deferred)
        {
            return await DeferAsync(connection, transaction, item, actor, args, cancellationToken);
        }

        if (move == Move.InProgress && !string.IsNullOrWhiteSpace(args.ForSession))
        {
            var (holder, unheld) = await HolderAsync(connection, transaction, item, actor, args.ForSession!, cancellationToken);
            if (holder is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return WriteResult.No(unheld!, item.Id, RefusalCodes.HolderUnknown);
            }

            args = args with { Holder = holder };
        }

        if (await WriteBundleAsync(connection, transaction, item, actor, args, cancellationToken) is { } unwritable)
        {
            await transaction.RollbackAsync(cancellationToken);
            return unwritable.For(item.Id);
        }

        var carried = move == Move.Done && item.Kind == "run"
            ? await CarryBacklogAsync(connection, transaction, item, actor, cancellationToken)
            : null;

        var refusal = await GuardAsync(connection, transaction, item, move, actor, args, cancellationToken);
        if (refusal is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return refusal.For(item.Id);
        }

        var forced = await ForcedAsync(connection, transaction, item, move, args, cancellationToken);
        var status = StatusOf(move);
        var resolution = ResolutionFor(status, args.Resolution);

        if (args.Commit is { Length: > 0 } sha)
        {
            await ArtifactAsync(connection, transaction, item.Id, "commit", sha, cancellationToken);
        }

        await FollowUpAsync(connection, transaction, item, actor, null, cancellationToken);
        await ApplyAsync(connection, transaction, item.Id, status, resolution, actor, cancellationToken);
        if (status == ItemStatus.Blocked)
        {
            await FollowUpAsync(connection, transaction, item, actor, followUp, cancellationToken);
        }

        if (Answered(item, status, args))
        {
            await AnswerAsync(connection, transaction, item, actor, args.Reason!.Trim(), cancellationToken);
        }

        if (Arrived(item, status, args.Reason))
        {
            await InsertNoteAsync(
                connection, transaction, item.WorkspaceId, actor, NoteKind.Observation, args.Reason!, item.Id, null,
                cancellationToken);
        }

        var findings = status == ItemStatus.Done
            ? await OpenFindingsAsync(connection, transaction, item, cancellationToken)
            : [];

        var claimLine = status == ItemStatus.InProgress
            ? await AcquireAsync(connection, transaction, item, actor, args, cancellationToken)
            : await ReleaseAsync(connection, transaction, item, status, cancellationToken);

        await EventAsync(
            connection,
            transaction,
            item.WorkspaceId,
            item.Id,
            actor,
            forced is null ? "status" : "forced_transition",
            $"{item.Ref} {Transitions.Name(item.Status)} → {Transitions.Name(status)}"
            + (args.Reason is { Length: > 0 } ? $": {Glyph.Flat(args.Reason)}" : string.Empty),
            new
            {
                from = Transitions.Name(item.Status),
                to = Transitions.Name(status),
                reason = args.Reason,
                forced,
            },
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return WriteResult.Ok(Wrote(item, status, args, forced, claimLine, carried, findings, actor, followUp));
    }

    private static string Wrote(
        ItemRow item,
        ItemStatus status,
        StatusArgs args,
        string[]? forced,
        string? claimLine,
        string? carried,
        IReadOnlyList<BlockerFact> findings,
        Actor actor,
        DateValue? followUp)
    {
        var lines = new List<string>
        {
            $"OK  {item.Ref}  {Transitions.Name(item.Status)} → {Transitions.Name(status)}",
        };

        if (args.Verify is { Confirmation: true } confirmation)
        {
            lines.Add($"    confirm {Confirmed.Text(confirmation.ConfirmedBy, confirmation.Quote)}");
            lines.Add("            recorded as a person's confirmation, not as a verification");
        }
        else if (args.Verify is { Inheritance: true } inheritance)
        {
            lines.Add($"    verify  ✓ by {Pg.Label(actor.RunnerFor(null))}: {Deviated.Inherited(inheritance.By, inheritance.Reason)}");
            lines.Add("            recorded as inherited; verify_cmd is unchanged");
        }
        else if (args.Verify is { } verify)
        {
            lines.Add($"    verify  {(verify.Passed is true ? "✓" : "✗")} by {Pg.Label(actor.RunnerFor(null))}: "
                      + Glyph.Row(verify.ResultLine, 76));

            if (verify.Substitution)
            {
                lines.Add($"            {Deviated.Substitute(verify.Command, verify.Reason)}; verify_cmd is unchanged");
            }
        }

        if (args.Criteria is { Length: > 0 } criteria)
        {
            lines.Add($"    criteria {Glyph.Row(string.Join(", ", criteria.Select(c => c.Id ?? "+new")), 80)}");
        }

        if (carried is { Length: > 0 })
        {
            lines.Add($"    backlog {Glyph.Flat(carried)}");
        }

        if (Answered(item, status, args))
        {
            lines.Add($"    answer  {Glyph.Row(args.Reason, 86)}");
            lines.Add("            recorded as a human verification and a decision note");
        }
        else if (Arrived(item, status, args.Reason))
        {
            lines.Add($"    arrived {Glyph.Row(args.Reason, 86)}");
            lines.Add("            recorded as an observation note on the wait");
        }
        else if (args.Reason is { Length: > 0 })
        {
            lines.Add($"    reason  {Glyph.Row(args.Reason, 86)}");
        }

        if (status == ItemStatus.Blocked && followUp is { } chase)
        {
            lines.Add($"    chase   {chase.Text} — work_agenda and work_next list it by this date");
        }

        if (args.Commit is { Length: > 0 })
        {
            lines.Add($"    commit  {Glyph.Flat(args.Commit)}");
        }

        if (claimLine is { Length: > 0 })
        {
            lines.Add($"    claim   {claimLine}");
        }

        if (forced is { Length: > 0 })
        {
            lines.Add($"    FORCED over {forced.Length} unmet condition(s) — recorded as a "
                    + "forced_transition, which");
            lines.Add("            work_audit lists permanently. Unmet:");
            lines.AddRange(forced.Select(f => $"              · {Glyph.Flat(f)}"));
        }

        lines.AddRange(DoneGuard.OpenFindingsNotice(item.Ref, findings));

        lines.Add(string.Empty);
        lines.Add(status switch
        {
            ItemStatus.InProgress => $"Next: do the work, then work_verify(ref:\"{item.Ref}\", "
                                     + "command:\"…\", result_line:\"…\", run_by:\"orchestrator\") — or close in "
                                     + $"one call: work_status(ref:\"{item.Ref}\", to:\"done\", verify:{{…}}, criteria:[…]).",
            ItemStatus.Done => "Next: work_next() — the frontier has just moved.",
            ItemStatus.Review => $"Next: work_verify(ref:\"{item.Ref}\", …) then "
                                 + $"work_status(ref:\"{item.Ref}\", to:\"done\") — or both in one: "
                                 + $"work_status(ref:\"{item.Ref}\", to:\"done\", verify:{{…}}, criteria:[…]).",
            ItemStatus.Blocked => $"Next: work_threads(scope:\"{item.Ref}\", include:\"deps\") — "
                                  + "what this is waiting on.",
            _ => "Next: work_next() for what is ready now.",
        });

        return string.Join("\n", lines);
    }

    /// <summary>
    /// doc 07 §2's per-row guards, plus §3's five. Everything that can refuse does so here, before
    /// anything is written, and each returns the whole refusal rather than the first line of it.
    /// </summary>
    private async Task<Refused?> GuardAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        Move move,
        Actor actor,
        StatusArgs args,
        CancellationToken cancellationToken)
    {
        switch (move)
        {
            case Move.Ready:
                return Coded(await ReadyRefusalAsync(connection, transaction, item, cancellationToken), RefusalCodes.NotReady);

            case Move.InProgress:
                return Coded(
                    await ClaimRefusalAsync(connection, transaction, item, actor, args, cancellationToken), RefusalCodes.ClaimHeld);

            case Move.Blocked when string.IsNullOrWhiteSpace(args.Reason):
                return Coded(Refusal.Blocked(
                    $"work_status({item.Ref} → blocked) without a reason.",
                    "a block nobody can read is the 84.5% failure in miniature — the next agent has "
                    + "to rediscover what stopped this",
                    $"work_status(ref:\"{item.Ref}\", to:\"blocked\", reason:\"…\")"),
                    RefusalCodes.ReasonMissing);

            case Move.Cancelled when string.IsNullOrWhiteSpace(args.Reason):
                return Coded(Refusal.Blocked(
                    $"work_status({item.Ref} → cancelled) without a reason.",
                    "cancelling is terminal and cannot be undone — the reason is the whole record of it",
                    $"work_status(ref:\"{item.Ref}\", to:\"cancelled\", reason:\"…\")",
                    $"work_status(ref:\"{item.Ref}\", to:\"deferred\", target:\"backlog\", reason:\"…\") "
                    + "if the work still needs doing, just not here"),
                    RefusalCodes.ReasonMissing);

            case Move.Done:
                return await DoneRefusalAsync(connection, transaction, item, args, cancellationToken);

            default:
                return null;
        }
    }

    private async Task<Refused?> DoneRefusalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        StatusArgs args,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<Unmet> unmet =
        [
            .. DoneGuard.Evaluate(await DoneFactsAsync(connection, transaction, item, args.Commit, cancellationToken)),
            .. BundleUnmet(item, args),
        ];

        if (item.Kind == "question" && string.IsNullOrWhiteSpace(args.Reason))
        {
            unmet = [
                .. unmet,
                new Unmet(
                    "a question closes with its answer, and none was given",
                    $"work_status(ref:\"{item.Ref}\", to:\"done\", reason:\"<the answer>\")")
                {
                    Code = RefusalCodes.AnswerMissing,
                },
            ];
        }

        if (item.Kind == WaitKind && string.IsNullOrWhiteSpace(args.Reason))
        {
            unmet = [.. unmet, WaitUnmet(item.Ref)];
        }

        if (unmet.Count == 0)
        {
            return null;
        }

        if (!args.Force)
        {
            return new Refused(Refusal.Transition(item.Ref, "done", unmet), CodesOf(unmet));
        }

        return string.IsNullOrWhiteSpace(args.Reason)
            ? Coded(Refusal.Blocked(
                $"work_status({item.Ref} → done, force:true) without a reason.",
                $"force writes a forced_transition over {unmet.Count} unmet condition(s) and work_audit "
                + "lists it permanently — the reason is what will be read there",
                $"work_status(ref:\"{item.Ref}\", to:\"done\", force:true, reason:\"…\")"),
                RefusalCodes.ForceReasonMissing)
            : null;
    }

    /// <summary>deadlines/3: the kind that waits on something outside and closes on a note of what arrived.</summary>
    internal const string WaitKind = "wait";

    /// <summary>A wait's <c>done</c> carries what arrived; with nothing said, there is no evidence it did.</summary>
    private static Unmet WaitUnmet(string reference)
        => new(
            "a wait closes with what arrived, and no reason was given",
            $"work_status(ref:\"{reference}\", to:\"done\", reason:\"<what arrived>\")")
        {
            Code = RefusalCodes.ArrivalMissing,
        };

    /// <summary>A wait closed with what arrived, which is journalled as an <c>observation</c> note on it.</summary>
    private static bool Arrived(ItemRow item, ItemStatus status, string? text)
        => item.Kind == WaitKind && status == ItemStatus.Done && !string.IsNullOrWhiteSpace(text);

    /// <summary>The unmet conditions a <c>force</c> went over, so the event records what was skipped.</summary>
    /// <summary>A question's <c>done</c> carries its answer in <c>reason</c> (doc 01 §4, condition 6).</summary>
    private static bool Answered(ItemRow item, ItemStatus status, StatusArgs args)
        => item.Kind == "question" && status == ItemStatus.Done && !string.IsNullOrWhiteSpace(args.Reason);

    /// <summary>
    /// The answer is the human's decision, so it is recorded as one: a passed <c>run_by = human</c>
    /// verification, which is what the dashboard reads as proof, and a <c>decision</c> note.
    /// </summary>
    private static async Task AnswerAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        Actor actor,
        string answer,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            INSERT INTO verification (id, workspace_id, item_id, result_line, passed, run_by, session_id)
            VALUES (@id, @workspace, @item, @result, true, 'human'::verify_runner, @session);
            """;

        await connection.ExecuteAsync(new CommandDefinition(
            sql,
            new
            {
                id = Guid.CreateVersion7(),
                workspace = item.WorkspaceId,
                item = item.Id,
                result = Glyph.Flat(answer),
                session = actor.SessionId,
            },
            transaction,
            cancellationToken: cancellationToken));

        await InsertNoteAsync(
            connection, transaction, item.WorkspaceId, actor, NoteKind.Decision, answer, item.Id, null, cancellationToken);
    }

    private async Task<string[]?> ForcedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        Move move,
        StatusArgs args,
        CancellationToken cancellationToken)
    {
        if (move != Move.Done || !args.Force)
        {
            return null;
        }

        IReadOnlyList<Unmet> unmet =
        [
            .. DoneGuard.Evaluate(await DoneFactsAsync(connection, transaction, item, args.Commit, cancellationToken)),
            .. BundleUnmet(item, args),
        ];

        return unmet.Count == 0 ? null : [.. unmet.Select(u => u.Problem)];
    }

    private async Task<string?> ReadyRefusalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT b.ref AS "Ref", b.status AS "Status"
            FROM   item_link l
            JOIN   item b ON b.id = l.from_item_id
            WHERE  l.to_item_id = @id
              AND  l.type = 'blocks'
              AND  b.status NOT IN ('done','cancelled','superseded')
            ORDER  BY b.ref;
            """;

        var open = (await connection.QueryAsync<Predecessor>(
            new CommandDefinition(sql, new { id = item.Id }, transaction, cancellationToken: cancellationToken)))
            .AsList();

        if (open.Count == 0)
        {
            return null;
        }

        return Refusal.Blocked(
            $"work_status({item.Ref} → ready). {open.Count} blocking predecessor(s) unfinished.",
            [
                .. open.Take(4).Select(b => new Unmet(
                    $"{b.Ref} blocks {item.Ref} and is {Transitions.Name(b.Status)}",
                    [
                        $"work_status(ref:\"{b.Ref}\", to:\"done\")",
                        $"work_link(from:\"{b.Ref}\", to:\"{item.Ref}\", type:\"blocks\", remove:true) "
                        + "if that dependency is stale",
                    ])),
            ]);
    }

    private static ItemStatus StatusOf(Move move) => move switch
    {
        Move.Ready => ItemStatus.Ready,
        Move.InProgress => ItemStatus.InProgress,
        Move.Blocked => ItemStatus.Blocked,
        Move.Review => ItemStatus.Review,
        Move.Done => ItemStatus.Done,
        Move.Cancelled => ItemStatus.Cancelled,
        Move.Superseded => ItemStatus.Superseded,
        _ => ItemStatus.Open,
    };

    /// <summary>
    /// <c>item_resolution_only_when_done</c> is a check constraint: <c>done</c> demands a resolution
    /// and every other status forbids one. A default here is what keeps that from being an error the
    /// agent has to learn.
    /// </summary>
    private static ItemResolution? ResolutionFor(ItemStatus status, string? asked)
    {
        if (status != ItemStatus.Done)
        {
            return null;
        }

        return Enum.TryParse<ItemResolution>(asked?.Trim(), ignoreCase: true, out var parsed)
               && Enum.IsDefined(parsed)
            ? parsed
            : ItemResolution.Accepted;
    }

    private static async Task ApplyAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid id,
        ItemStatus status,
        ItemResolution? resolution,
        Actor actor,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            UPDATE item
               SET status     = @status::item_status,
                   resolution = @resolution::item_resolution,
                   started_at = CASE WHEN @status = 'in_progress'
                                     THEN coalesce(started_at, now()) ELSE started_at END,
                   closed_at  = CASE WHEN @status IN ('done','cancelled','superseded')
                                     THEN coalesce(closed_at, now()) ELSE NULL END,
                   closed_by  = CASE WHEN @status IN ('done','cancelled','superseded')
                                     THEN @actor ELSE closed_by END,
                   revision   = revision + 1
             WHERE id = @id;
            """;

        await connection.ExecuteAsync(new CommandDefinition(
            sql,
            new
            {
                id,
                status = Pg.Label(status),
                resolution = resolution is null ? null : Pg.Label(resolution.Value),
                actor = actor.Name,
            },
            transaction,
            cancellationToken: cancellationToken));
    }

    private static async Task<ItemRow> LoadAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid id,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT i.id           AS "Id",
                   i.workspace_id AS "WorkspaceId",
                   i.ref          AS "Ref",
                   i.kind         AS "Kind",
                   i.title        AS "Title",
                   i.intent       AS "Intent",
                   i.status       AS "Status",
                   i.verify_cmd   AS "VerifyCmd",
                   i.parent_id    AS "ParentId",
                   i.ref_scope_id AS "RefScopeId",
                   i.revision     AS "Revision",
                   k.requires_verify   AS "RequiresVerify",
                   k.requires_commit   AS "RequiresCommit",
                   k.requires_criteria AS "RequiresCriteria",
                   i.started_at   AS "StartedAt",
                   i.verify_manual AS "VerifyManual",
                   i.opened_at    AS "OpenedAt"
            FROM   item i
            JOIN   item_kind k ON k.key = i.kind
            WHERE  i.id = @id
            FOR    NO KEY UPDATE OF i;
            """;

        return await connection.QuerySingleAsync<ItemRow>(
            new CommandDefinition(sql, new { id }, transaction, cancellationToken: cancellationToken));
    }

    private async Task<DoneFacts> DoneFactsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        string? commit,
        CancellationToken cancellationToken)
    {
        const string criteriaSql =
            """
            SELECT seq AS "Seq", text AS "Text", checked AS "Checked"
            FROM   item_criterion WHERE item_id = @id ORDER BY seq;
            """;

        const string verificationSql =
            """
            SELECT passed AS "Passed", command AS "Command", run_by AS "RunBy", confirmed_by AS "ConfirmedBy",
                   basis AS "Basis", reason AS "Reason", inherited_from AS "InheritedFrom"
            FROM   verification WHERE item_id = @id ORDER BY at DESC;
            """;

        // A finding is a child row, but condition 4 governs it and only at blocker severity — so a
        // minor finding must not close this off through condition 3's back door. A guard that
        // refuses honest work as well as dishonest work is the failure this unit is most at risk of.
        const string childrenSql =
            """
            SELECT ref FROM item
            WHERE  parent_id = @id
              AND  kind <> 'finding'
              AND  status NOT IN ('done','cancelled','superseded')
            ORDER  BY seq;
            """;

        const string blockerSql =
            """
            SELECT ref AS "Ref", title AS "Title"
            FROM   item
            WHERE  parent_id = @id
              AND  kind = 'finding'
              AND  severity = 'blocker'
              AND  status NOT IN ('done','cancelled','superseded')
            ORDER  BY ref;
            """;

        const string commitSql =
            "SELECT EXISTS (SELECT 1 FROM artifact WHERE item_id = @id AND kind = 'commit');";

        var parameters = new { id = item.Id };

        var criteria = (await connection.QueryAsync<CriterionFact>(
            new CommandDefinition(criteriaSql, parameters, transaction, cancellationToken: cancellationToken)))
            .AsList();

        var verifications = new List<VerificationFact>();
        foreach (var row in await connection.QueryAsync<VerificationFactRow>(
                     new CommandDefinition(verificationSql, parameters, transaction, cancellationToken: cancellationToken)))
        {
            // An inherited row lends nothing once its source stops holding — reopened, or its own pass gone.
            var holds = row is { Basis: EvidenceBasis.Inherited, Passed: true, InheritedFrom: { } source }
                        && (await InheritanceUnmetAsync(
                            connection, transaction, item.Id, item.OpenedAt, item.Ref, source, "source",
                            cancellationToken)).Count == 0;

            verifications.Add(new VerificationFact(
                row.Passed, row.Command, row.RunBy, row.ConfirmedBy, row.Basis, row.Reason, holds));
        }

        var children = (await connection.QueryAsync<string>(
            new CommandDefinition(childrenSql, parameters, transaction, cancellationToken: cancellationToken)))
            .AsList();

        var blockers = (await connection.QueryAsync<BlockerFact>(
            new CommandDefinition(blockerSql, parameters, transaction, cancellationToken: cancellationToken)))
            .AsList();

        var hasCommit = commit is { Length: > 0 } || await connection.ExecuteScalarAsync<bool>(
            new CommandDefinition(commitSql, parameters, transaction, cancellationToken: cancellationToken));

        var subtreeFindings = item.Kind is "run" or "phase"
            ? await SubtreeFindingsAsync(connection, transaction, item, cancellationToken)
            : null;

        return new DoneFacts(
            item.Ref,
            item.Kind,
            item.VerifyCmd,
            item.RequiresVerify,
            item.RequiresCommit,
            hasCommit,
            criteria,
            verifications,
            children,
            blockers,
            subtreeFindings,
            item.VerifyManual);
    }

    /// <summary>
    /// Condition 6's facts: every open finding below a run or phase, at any depth. <c>ancestors</c>
    /// is the trigger-maintained path every subtree read in Queries/ uses. A blocker directly on the
    /// item is left to condition 4, so it is not listed twice.
    /// </summary>
    private static async Task<IReadOnlyList<FindingFact>> SubtreeFindingsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT ref AS "Ref", title AS "Title", severity AS "Severity"
            FROM   item
            WHERE  ancestors @> ARRAY[@id]::uuid[]
              AND  kind = 'finding'
              AND  status NOT IN ('done','cancelled','superseded')
              AND  NOT (parent_id = @id AND severity = 'blocker')
            ORDER  BY array_length(ancestors, 1), seq, ref;
            """;

        return (await connection.QueryAsync<FindingFact>(new CommandDefinition(
            sql, new { id = item.Id }, transaction, cancellationToken: cancellationToken))).AsList();
    }

    /// <summary>
    /// The open non-blocker findings directly under an item that has just closed. They do not hold a
    /// task (condition 4), so the close names them rather than letting them outlive their run unseen.
    /// </summary>
    private static async Task<IReadOnlyList<BlockerFact>> OpenFindingsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT ref AS "Ref", title AS "Title"
            FROM   item
            WHERE  parent_id = @id
              AND  kind = 'finding'
              AND  severity IS DISTINCT FROM 'blocker'
              AND  status NOT IN ('done','cancelled','superseded')
            ORDER  BY seq, ref;
            """;

        return (await connection.QueryAsync<BlockerFact>(new CommandDefinition(
            sql, new { id = item.Id }, transaction, cancellationToken: cancellationToken))).AsList();
    }

    private async Task<(ScopeRef? Item, string? Refusal)> ResolveAsync(
        Guid workspaceId,
        string? reference,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return (null, Refusal.Blocked(
                "this call needs a ref.",
                "every write addresses one item, and a ref is the only address there is",
                "work_next() for what is ready, or work_tree() for every ref that exists"));
        }

        var matches = await board.ResolveAsync(workspaceId, reference.Trim(), cancellationToken);

        return matches.Count switch
        {
            1 => (matches[0], null),
            > 1 => (null, Ambiguous(
                reference,
                matches.Count,
                await board.UniqueRefsAsync(workspaceId, matches.Take(4), cancellationToken))),
            _ => (null, Refusal.Blocked(
                $"no item has ref \"{reference}\".",
                "refs come from the server, never from invention",
                $"work_search(q:\"{reference}\") to find it",
                "work_tree() to see every ref that exists")),
        };
    }

    /// <summary>
    /// ws/13. Each retry is a form <see cref="BoardQueries.UniqueRefsAsync"/> checked resolves to one
    /// match alone; the work_get line shows which is which, and work_tree is the way to a match that
    /// no form singles out.
    /// </summary>
    private static string Ambiguous(string reference, int count, IReadOnlyList<string> forms)
    {
        var routes = forms.Select(f => $"retry with ref:\"{f}\"").ToList();

        routes.Add(forms.Count > 0
            ? $"work_get(refs:[{string.Join(", ", forms.Select(f => $"\"{f}\""))}]) to see which is which"
            : "work_tree() to see where each one sits");

        return Refusal.Blocked(
            $"ref \"{reference}\" matches {count} items.",
            "a ref is numbered within its run, and a run within its project; this one names more than one item",
            [.. routes]);
    }

    private static async Task EventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid workspaceId,
        Guid? itemId,
        Actor actor,
        string kind,
        string summary,
        object payload,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            INSERT INTO event (workspace_id, item_id, actor, role, kind, payload, summary, session_id)
            VALUES (@workspace, @item, @actor, @role::actor_role, @kind, @payload::jsonb, @summary, @session);
            """;

        await connection.ExecuteAsync(new CommandDefinition(
            sql,
            new
            {
                workspace = workspaceId,
                item = itemId,
                actor = actor.Name,
                session = actor.SessionId,
                role = Pg.Label(actor.Role),
                kind,
                payload = JsonSerializer.Serialize(payload),
                summary = Glyph.Flat(summary),
            },
            transaction,
            cancellationToken: cancellationToken));
    }

    private static async Task ArtifactAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid itemId,
        string kind,
        string value,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            INSERT INTO artifact (id, item_id, kind, value)
            VALUES (@id, @item, @kind, @value);
            """;

        await connection.ExecuteAsync(new CommandDefinition(
            sql,
            new { id = Guid.CreateVersion7(), item = itemId, kind, value },
            transaction,
            cancellationToken: cancellationToken));
    }

    /// <summary>
    /// The first ref of the given shape that is free inside this item's ref scope, and not held by a run
    /// directly under that scope either, since <c>scope/ref</c> reaches both (mcp-fit/1).
    /// </summary>
    private static Task<string> FreeRefAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid workspaceId,
        Guid? refScopeId,
        Func<int, string> shape,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT EXISTS (
              SELECT 1 FROM item
              WHERE workspace_id = @workspace AND lower(ref) = lower(@ref)
                AND (ref_scope_id IS NOT DISTINCT FROM @scope
                     OR (ref_scope_id = id AND parent_id = @scope)));
            """;

        return FirstFreeAsync(
            connection, transaction, sql, shape, r => new { workspace = workspaceId, scope = refScopeId, @ref = r },
            cancellationToken);
    }

    /// <summary>
    /// A project or a run is its own ref scope, so the probe above never sees its siblings. Its ref is free
    /// when no sibling of a self-scoping kind holds it (the <see cref="Migrations.ScopeRefUnique"/> index) and
    /// nothing numbered in the parent's scope does either, since <c>parent/ref</c> reaches both.
    /// </summary>
    private static Task<string> FreeSiblingRefAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid workspaceId,
        Guid? parentId,
        Guid? parentScopeId,
        Func<int, string> shape,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT EXISTS (
              SELECT 1 FROM item
              WHERE workspace_id = @workspace AND lower(ref) = lower(@ref)
                AND ((ref_scope_id = id AND parent_id IS NOT DISTINCT FROM @parent)
                     OR ref_scope_id IS NOT DISTINCT FROM @scope));
            """;

        return FirstFreeAsync(
            connection, transaction, sql, shape,
            r => new { workspace = workspaceId, parent = parentId, scope = parentScopeId, @ref = r },
            cancellationToken);
    }

    private static async Task<string> FirstFreeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string takenSql,
        Func<int, string> shape,
        Func<string, object> parameters,
        CancellationToken cancellationToken)
    {
        for (var n = 1; n < 500; n++)
        {
            var candidate = shape(n);
            var taken = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                takenSql,
                parameters(candidate),
                transaction,
                cancellationToken: cancellationToken));

            if (!taken)
            {
                return candidate;
            }
        }

        return $"x{Guid.CreateVersion7():n}"[..8];
    }

    private static async Task<decimal> NextSeqAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid? parentId,
        CancellationToken cancellationToken)
    {
        const string sql =
            "SELECT coalesce(max(seq), 0) + 1 FROM item WHERE parent_id IS NOT DISTINCT FROM @parent;";

        return await connection.ExecuteScalarAsync<decimal>(new CommandDefinition(
            sql,
            new { parent = parentId },
            transaction,
            cancellationToken: cancellationToken));
    }
}
