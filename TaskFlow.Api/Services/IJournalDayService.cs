using TaskFlow.Api.Models;

namespace TaskFlow.Api.Services;

/// <summary>
/// The one place that decides whether a journal day exists, whether it starts, and whether tasks carry forward.
/// </summary>
public interface IJournalDayService
{
    /// <summary>
    /// Returns the entry for a date, creating it when missing. Never carries tasks. A lost creation race returns the
    /// winner's entry with <c>Created = false</c>.
    /// </summary>
    Task<(JournalEntry Entry, bool Created)> GetOrCreateAsync(DateOnly date, string? title = null, string? summary = null);

    /// <summary>
    /// Gets or creates the day, and when the date is the user's today (from the non-nullable offset, with no UTC
    /// fallback) carries incomplete tasks into it on every call. Any other date never carries. The returned entry is
    /// always re-read.
    /// </summary>
    Task<(JournalEntry Entry, bool Started, IReadOnlyList<int> MovedTaskItemIds)> GetOrStartDayAsync(DateOnly date, int offsetMinutes);
}
