namespace Workman.Core.Queries;

/// <summary>
/// doc 16 §2 — a lease is a promise about who is working now, and it can lapse; the status it rode in on cannot.
/// An item is <em>unattended</em> when it is <c>in_progress</c> and no live claim holds it. That is derived from
/// the claim table, never stored, and these fragments are the one spelling of it every surface reads. They expect
/// the claim as <c>c</c>, its item as <c>i</c> and the holding session as <c>hs</c>.
/// </summary>
internal static class Leases
{
    /// <summary>
    /// Claim <c>c</c> is gone without anyone moving its item: a lease not swept yet, one the sweep released, or one
    /// released because its session was revoked or its name released while the item was still in progress.
    /// </summary>
    public const string Lapsed =
        """
        ((c.released_at IS NULL AND c.expires_at < now())
         OR c.release_reason = 'expired'
         OR (c.release_reason IN ('revoked','session_released') AND i.status = 'in_progress'))
        """;

    /// <summary>No claim on item <c>i</c> is live right now.</summary>
    public const string NoLiveClaim =
        """
        NOT EXISTS (SELECT 1 FROM claim live
                    WHERE live.item_id = i.id AND live.released_at IS NULL AND live.expires_at >= now())
        """;

    /// <summary>When claim <c>c</c> stopped holding: its expiry, or its release when that came first (a revoke).</summary>
    public const string LapsedAt = "least(coalesce(c.released_at, c.expires_at), c.expires_at)";

    /// <summary>The holder as surfaces print it, a released session's tombstone suffix cut off.</summary>
    public const string Holder =
        "coalesce(split_part(hs.name, '~released~', 1), c.agent_name) || coalesce(' (for ' || c.claimed_by || ')', '')";

    /// <summary>
    /// The nearest run above item <c>i</c> (or <c>i</c> itself), as <c>run.id</c>, <c>run.ref</c> and
    /// <c>run.qualified</c> — what attention folds its lease lines by.
    /// </summary>
    public const string RunOf =
        """
        LEFT JOIN LATERAL (
          SELECT r.id, r.ref,
                 CASE WHEN rs.ref IS NULL THEN r.ref ELSE rs.ref || '/' || r.ref END AS qualified
          FROM   item r
          LEFT   JOIN item rs ON rs.id = r.ref_scope_id AND rs.id <> r.id
          WHERE  r.kind = 'run' AND (r.id = i.id OR r.id = ANY(i.ancestors))
          ORDER  BY coalesce(array_position(i.ancestors, r.id), 2147483647) DESC
          LIMIT  1) run ON true
        """;
}
