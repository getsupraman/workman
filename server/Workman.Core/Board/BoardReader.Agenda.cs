using Workman.Core.Queries;
using Workman.Core.Rendering;
using Workman.Core.Writing;

namespace Workman.Core.Board;

public sealed partial class BoardReader
{
    /// <summary>Rows per agenda section when the caller names no limit; a longer section pages (doc 16 §5).</summary>
    public const int AgendaDefaultLimit = 20;

    /// <summary>work_agenda's question, as of the injected clock: the record GET /api/v1/agenda renders too.</summary>
    public async Task<Agenda> AgendaOfAsync(
        ScopeResult.Found scope,
        DateValue until,
        DateValue? since,
        CancellationToken cancellationToken = default)
    {
        var home = await board.RunOfAsync(scope.Item.Id, cancellationToken);
        return await board.AgendaAsync(
            scope.WorkspaceId,
            scope.Item.Id,
            home?.Id ?? scope.Item.Id,
            until,
            since,
            _clock.GetUtcNow(),
            cancellationToken);
    }

    /// <summary>
    /// work_agenda: overdue, due by <paramref name="until"/>, and became actionable since <paramref name="since"/>
    /// (the start of today in the workspace's zone when none is given); then, only when one has a chase date, the
    /// blocked items by their follow_up (doc 16 §7).
    /// </summary>
    public Task<string> AgendaAsync(
        ScopeResult.Found scope,
        DateValue until,
        DateValue? since,
        CancellationToken cancellationToken = default)
        => AgendaAsync(scope, until, since, AgendaDefaultLimit, 0, cancellationToken);

    /// <summary>
    /// The agenda, each section paged alike: <paramref name="after"/> rows skipped, at most <paramref name="limit"/>
    /// shown. A section that fits prints as it always did; one that does not prints its range of the total, its count
    /// per run when it spans several, and the call for the next page, which pages every section the same way.
    /// </summary>
    public async Task<string> AgendaAsync(
        ScopeResult.Found scope,
        DateValue until,
        DateValue? since,
        int limit,
        int after,
        CancellationToken cancellationToken = default)
    {
        var agenda = await AgendaOfAsync(scope, until, since, cancellationToken);
        var at = await CallableAsync(scope.Item, cancellationToken);
        var lines = new List<string>
        {
            $"AGENDA  {scope.Item.Ref}  ·  zone {agenda.Zone}  ·  as of {agenda.Now.UtcDateTime:yyyy-MM-dd HH:mm} UTC",
        };

        string Call(int from)
            => $"work_agenda(scope:\"{at}\", until:\"{until.Text}\""
               + (since is { } s ? $", since:\"{s.Text}\"" : string.Empty)
               + (limit != AgendaDefaultLimit ? $", limit:{limit}" : string.Empty)
               + (from > 0 ? $", after:{from}" : string.Empty)
               + ")";

        var shown = Section(lines, "OVERDUE", agenda.Overdue, limit, after, Call)
            .Concat(Section(lines, $"DUE BY {until.Text}", agenda.DueBy, limit, after, Call))
            .Concat(Section(lines, $"ACTIONABLE SINCE {since?.Text ?? "the start of today"}", agenda.Actionable, limit, after, Call))
            .Concat(agenda.Waiting.Count == 0
                ? []
                : Section(lines, "WAITING, BY FOLLOW-UP", agenda.Waiting, limit, after, Call))
            .ToList();

        var first = shown.FirstOrDefault();
        lines.Add(string.Empty);
        lines.Add(first is null
            ? $"Next: nothing dated needs you — work_brief(scope:\"{scope.Item.Ref}\") to resume."
            : $"Next: work_get(refs:[\"{first.Ref}\"]) for the full brief.");

        return string.Join("\n", lines);
    }

    /// <summary>Renders one section's page and returns the rows it showed.</summary>
    private static List<AgendaRow> Section(
        List<string> lines,
        string title,
        IReadOnlyList<AgendaRow> rows,
        int limit,
        int after,
        Func<int, string> call)
    {
        var start = Math.Min(after, rows.Count);
        var page = rows.Skip(start).Take(limit).ToList();
        var end = start + page.Count;

        lines.Add(string.Empty);
        if (rows.Count == 0 || page.Count == rows.Count)
        {
            lines.Add($"{title} ({rows.Count})");
        }
        else if (page.Count == 0)
        {
            lines.Add($"{title} ({rows.Count})");
            lines.Add($"  none after row {start}");
            return page;
        }
        else
        {
            lines.Add($"{title} ({Paging.Rows(start, end, rows.Count)})");
            lines.AddRange(PerRun(rows));
        }

        if (rows.Count == 0)
        {
            lines.Add("  none");
            return page;
        }

        foreach (var row in page)
        {
            var parts = new List<string> { $"  {row.Ref}  {Glyph.Flat(row.Title)}" };
            if (row.Due is { Length: > 0 } due)
            {
                parts.Add($"due {due}");
            }

            if (row.FollowUp is { Length: > 0 } followUp)
            {
                parts.Add($"chase {followUp}" + (row.ChaseOverdue ? ", overdue" : string.Empty));
            }

            parts.Add(row.Status);
            if (row.HeldBy is { Length: > 0 } holder)
            {
                parts.Add($"held by {Glyph.Flat(holder)}");
            }

            if (row.Blockers.Length > 0)
            {
                parts.Add($"blocked by {string.Join(", ", row.Blockers)}");
            }

            lines.Add(string.Join("  ·  ", parts));
        }

        if (end < rows.Count)
        {
            lines.AddRange(Paging.More("  ", call(end), end));
        }

        return page;
    }

    /// <summary>
    /// <c>  by run  run-a 12 · run-b 4</c>, most rows first, wrapped inside the width budget — only for a section that
    /// spans more than one run: with one run the count in the header is already the run's.
    /// </summary>
    private static IEnumerable<string> PerRun(IReadOnlyList<AgendaRow> rows)
    {
        var runs = rows
            .GroupBy(r => r.Run ?? Glyph.None)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{Glyph.Flat(g.Key)} {g.Count()}")
            .ToList();
        if (runs.Count < 2)
        {
            yield break;
        }

        const string lead = "  by run  ";
        var line = lead;
        foreach (var run in runs)
        {
            var next = line.Length == lead.Length ? line + run : $"{line} · {run}";
            if (next.Length > Columns.Width && line.Length > lead.Length)
            {
                yield return line;
                next = new string(' ', lead.Length) + run;
            }

            line = next;
        }

        yield return line;
    }
}
