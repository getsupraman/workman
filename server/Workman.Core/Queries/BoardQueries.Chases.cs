namespace Workman.Core.Queries;

/// <summary>
/// doc 16 §7 — a blocked item with a chase date. <see cref="Ref"/> is bare inside the home run and qualified outside
/// it, as on the agenda; <see cref="FollowUp"/> is the date as written, <see cref="FollowUpEnd"/> the instant the
/// workspace's zone reads it as, and <see cref="Reason"/> the reason of its latest move to blocked.
/// </summary>
public sealed record ChaseRow(
    Guid Id,
    string Ref,
    string Kind,
    string Title,
    string FollowUp,
    DateTimeOffset FollowUpEnd,
    bool Overdue,
    string? Reason);

public sealed partial class BoardQueries
{
    /// <summary>The blocked items under <paramref name="scopeItemId"/> with a chase date: an overdue chase first, then by date.</summary>
    public async Task<IReadOnlyList<ChaseRow>> ChasesAsync(
        Guid scopeItemId,
        Guid? homeScopeId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        const string sql =
            """
            WITH chased AS (
              SELECT i.*, item_follow_up_end(i) AS fu_end
              FROM   item i
              WHERE  (i.id = @scope OR i.ancestors @> ARRAY[@scope]::uuid[])
                AND  i.status = 'blocked'
                AND  (i.follow_up_on IS NOT NULL OR i.follow_up_at IS NOT NULL)
            )
            SELECT c.id AS "Id",
                   CASE WHEN c.ref_scope_id IS NOT DISTINCT FROM @home OR rs.id IS NULL
                        THEN c.ref ELSE rs.ref || '/' || c.ref END AS "Ref",
                   c.kind AS "Kind",
                   c.title AS "Title",
                   coalesce(to_char(c.follow_up_on, 'YYYY-MM-DD'),
                            to_char(c.follow_up_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"')) AS "FollowUp",
                   c.fu_end AS "FollowUpEnd",
                   c.fu_end <= @now AS "Overdue",
                   (SELECT nullif(e.payload->>'reason', '')
                    FROM   event e
                    WHERE  e.item_id = c.id
                      AND  e.kind IN ('status','forced_transition')
                      AND  e.payload->>'to' = 'blocked'
                    ORDER  BY e.seq DESC
                    LIMIT  1) AS "Reason"
            FROM   chased c
            LEFT   JOIN item rs ON rs.id = c.ref_scope_id AND rs.id <> c.id
            ORDER  BY (c.fu_end <= @now) DESC, c.fu_end, c.ref;
            """;

        return await ListAsync<ChaseRow>(sql, new { scope = scopeItemId, home = homeScopeId, now }, cancellationToken);
    }
}
