namespace Workman.Core.Rendering;

/// <summary>
/// doc 16 §5 — the one paging contract of agenda sections, the attention resource, <c>work_threads</c> and
/// <c>work_search</c>: a truncated list prints its range and total, and ends with the exact call that returns
/// the next page. An untruncated list prints none of this, so its bytes do not move.
/// </summary>
public static class Paging
{
    /// <summary>The largest page any of these views prints.</summary>
    public const int MaxLimit = 200;

    /// <summary><c>rows 21–40 of 168</c>: <paramref name="start"/> rows skipped, the page ends at <paramref name="end"/>.</summary>
    public static string Rows(int start, int end, int total) => $"rows {start + 1}–{end} of {total}";

    /// <summary>
    /// <c>More: &lt;call&gt; for rows 41 on.</c> The call is never cut (doc 06 §1); past the width budget the tail
    /// goes on an indented continuation instead.
    /// </summary>
    public static IEnumerable<string> More(string indent, string call, int end)
    {
        var head = $"{indent}More: {call}";
        var tail = $"for rows {end + 1} on.";
        if (head.Length + 1 + tail.Length <= Columns.Width)
        {
            yield return $"{head} {tail}";
            yield break;
        }

        yield return head;
        yield return $"{indent}      {tail}";
    }
}
