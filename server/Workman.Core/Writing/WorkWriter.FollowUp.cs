using Npgsql;
using Workman.Core.Rendering;

namespace Workman.Core.Writing;

/// <summary>
/// doc 16 §7 — waiting as state. <c>work_status(ref, "blocked", reason:, follow_up:)</c> stores the chase date beside
/// the reason, parsed as <c>due</c> is (<see cref="DateValue"/>) and read in the workspace's zone by
/// <c>item_follow_up_end</c>. Leaving <c>blocked</c> by any move clears it, journalled as a <c>dates_changed</c> event
/// like every other date; the <c>FollowUp</c> migration's check refuses a chase date on any other status.
/// </summary>
public sealed partial class WorkWriter
{
    /// <summary>The chase date the call carries, or the refusal: only <c>blocked</c> takes one, and it must be a date.</summary>
    private static (DateValue? FollowUp, Refused? Refusal) FollowUpOf(string reference, Move move, StatusArgs args)
    {
        if (args.FollowUp is not { } text || Blank(text))
        {
            return (null, null);
        }

        if (move != Move.Blocked)
        {
            return (null, Coded(Refusal.Blocked(
                $"work_status({reference} → {Transitions.Name(move)}) with follow_up.",
                "follow_up is the chase date of a block; only to:\"blocked\" takes one, and leaving blocked clears it",
                $"work_status(ref:\"{reference}\", to:\"blocked\", reason:\"<what it waits on>\", follow_up:\"2026-11-20\")",
                $"work_status(ref:\"{reference}\", to:\"{Transitions.Name(move)}\") without follow_up"),
                RefusalCodes.FollowUpNotBlocked));
        }

        var (value, problem) = DateValue.Parse(text);
        if (value is null)
        {
            var example = $"work_status(ref:\"{reference}\", to:\"blocked\", reason:\"…\", ";
            return (null, Coded(Refusal.Blocked(
                $"work_status({reference} → blocked) — follow_up \"{Glyph.Flat(text.Trim())}\" is not a date.",
                $"{problem}: follow_up is a day, YYYY-MM-DD (that whole day in the workspace's time zone), "
                + "or an ISO date-time with Z or an offset",
                $"{example}follow_up:\"2026-11-20\")",
                $"{example}follow_up:\"2026-11-20T17:00:00+01:00\")"),
                RefusalCodes.DateInvalid));
        }

        return (value, null);
    }

    /// <summary>
    /// Sets the item's chase date to <paramref name="to"/>, null to clear it, and journals the change as
    /// <c>dates_changed {field:"follow_up", from, to}</c>. Nothing is written when the value does not move.
    /// </summary>
    private static async Task FollowUpAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid workspaceId,
        Guid itemId,
        string reference,
        Actor actor,
        DateValue? to,
        CancellationToken cancellationToken)
    {
        DateValue? from;
        await using (var read = new NpgsqlCommand(
            "SELECT follow_up_on, follow_up_at FROM item WHERE id = @id;", connection, transaction))
        {
            Bind(read, "id", itemId);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return;
            }

            from = DateValue.From(
                reader.IsDBNull(0) ? null : reader.GetFieldValue<DateOnly>(0),
                reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1));
        }

        if (from?.Text == to?.Text)
        {
            return;
        }

        await using (var write = new NpgsqlCommand(
            "UPDATE item SET follow_up_on = @on::date, follow_up_at = @at::timestamptz WHERE id = @id;",
            connection,
            transaction))
        {
            Bind(write, "id", itemId);
            Bind(write, "on", to?.Day);
            Bind(write, "at", to?.At);
            await write.ExecuteNonQueryAsync(cancellationToken);
        }

        await JournalDatesAsync(
            connection, transaction, workspaceId, itemId, reference, actor,
            [("follow_up", from, new DateChange(true, to))],
            cancellationToken);
    }

    private static Task FollowUpAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ItemRow item,
        Actor actor,
        DateValue? to,
        CancellationToken cancellationToken)
        => FollowUpAsync(connection, transaction, item.WorkspaceId, item.Id, item.Ref, actor, to, cancellationToken);
}
