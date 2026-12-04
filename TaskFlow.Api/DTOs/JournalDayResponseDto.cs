namespace TaskFlow.Api.DTOs;

/// <summary>Response of POST JournalEntries/by-date/{date}.</summary>
public class JournalDayResponseDto
{
    public required JournalEntryResponseDto Entry { get; set; }

    /// <summary>True when this call created the day's entry.</summary>
    public bool Started { get; set; }

    public int MovedCount { get; set; }
    public IReadOnlyList<int> MovedTaskItemIds { get; set; } = [];
}
