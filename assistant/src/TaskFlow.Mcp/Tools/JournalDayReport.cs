using TaskFlow.Mcp.Api;

namespace TaskFlow.Mcp.Tools;

/// <summary>
/// The one place that words what starting a journal day did: that the day was started and which unfinished tasks the API
/// moved into it. All four journal tools use it, on success and on the failures that follow a successful start.
/// </summary>
internal static class JournalDayReport
{
    private const int MaxNamedIds = 20;
    private const int MaxTitleLength = 80;

    /// <summary>
    /// Null when the start changed nothing worth saying (the day existed and no task moved). <paramref name="titles"/> is
    /// optional: a task shows as "#id title" where its title is known, otherwise as "#id".
    /// </summary>
    public static string? Build(JournalDayDto result, DateOnly day, IReadOnlyDictionary<int, string>? titles = null)
    {
        var parts = new List<string>();
        if (result.Started)
        {
            parts.Add($"started the journal for {day:yyyy-MM-dd}.");
        }

        if (result.MovedCount > 0)
        {
            var count = $"{result.MovedCount} unfinished task{(result.MovedCount == 1 ? string.Empty : "s")}";
            var ids = result.Moved;
            if (ids.Count == 0)
            {
                parts.Add($"Moved {count} into this day from earlier days.");
            }
            else
            {
                var idsOnly = false;
                var shown = ids.Take(MaxNamedIds).Select(id =>
                {
                    if (titles is not null && titles.TryGetValue(id, out var title))
                    {
                        return $"#{id} {Formatting.Preview(title, MaxTitleLength)}";
                    }

                    idsOnly = true;
                    return $"#{id}";
                }).ToList();
                var more = ids.Count > MaxNamedIds ? $" and {ids.Count - MaxNamedIds} more" : string.Empty;
                var hint = idsOnly || ids.Count > MaxNamedIds ? " Titles are available from list_tasks." : string.Empty;
                parts.Add($"Moved {count} into this day from earlier days: {string.Join("; ", shown)}{more}.{hint}");
            }
        }

        return parts.Count == 0 ? null : "Note: " + string.Join(" ", parts);
    }

    /// <summary>Adds the report to an error message when there is one, so a failure after the start does not hide the carry.</summary>
    public static string WithReport(string message, string? report) =>
        string.IsNullOrEmpty(report) ? message : $"{message}{(message.Contains('\n') ? "\n" : " ")}{report}";
}
