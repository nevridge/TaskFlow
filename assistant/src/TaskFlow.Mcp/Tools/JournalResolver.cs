using TaskFlow.Mcp.Api;

namespace TaskFlow.Mcp.Tools;

/// <summary>
/// Resolves a journal day with one API call. Start (POST by-date) creates the day if missing and, for the caller's today,
/// moves unfinished tasks into it. Read (GET by-date) never creates or moves anything.
/// </summary>
internal static class JournalResolver
{
    public static Task<JournalDayDto> StartAsync(TaskFlowApiClient api, DateOnly date, int timezoneOffsetMinutes, CancellationToken ct) =>
        api.StartJournalDayAsync(date, timezoneOffsetMinutes, ct);

    /// <summary>Null when there is no entry for the date.</summary>
    public static Task<JournalEntryDto?> ReadAsync(TaskFlowApiClient api, DateOnly date, int timezoneOffsetMinutes, CancellationToken ct) =>
        api.GetJournalDayAsync(date, timezoneOffsetMinutes, ct);
}
