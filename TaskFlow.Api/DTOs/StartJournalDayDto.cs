namespace TaskFlow.Api.DTOs;

/// <summary>Body of POST JournalEntries/by-date/{date}.</summary>
public class StartJournalDayDto
{
    /// <summary>The caller's UTC offset in minutes (-720..840). Required: it decides which day is the user's today.</summary>
    public int? TimezoneOffsetMinutes { get; set; }
}
