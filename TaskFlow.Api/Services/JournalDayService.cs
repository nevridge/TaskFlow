using TaskFlow.Api.Helpers;
using TaskFlow.Api.Models;
using TaskFlow.Api.Repositories;

namespace TaskFlow.Api.Services;

public class JournalDayService(IJournalEntryRepository journalRepo) : IJournalDayService
{
    private readonly IJournalEntryRepository _journalRepo = journalRepo;

    public async Task<(JournalEntry Entry, bool Created)> GetOrCreateAsync(DateOnly date, string? title = null, string? summary = null)
    {
        var existing = await _journalRepo.GetByDateAsync(date);
        if (existing is not null)
        {
            return (existing, false);
        }

        try
        {
            var created = await _journalRepo.AddAsync(new JournalEntry
            {
                Title = title ?? $"Journal {date:MM-dd-yyyy}",
                Summary = summary,
                Date = date,
            });
            return (created, true);
        }
        catch (DuplicateJournalDateException)
        {
            // A concurrent request created the entry between our miss and our insert; it is the winner.
            var winner = await _journalRepo.GetByDateAsync(date);
            return winner is null
                // Unreachable in practice: the exception means a row for this date was just committed.
                ? throw new InvalidOperationException($"Journal entry for {date:yyyy-MM-dd} reported as duplicate but was not found.")
                : (winner, false);
        }
    }

    public async Task<(JournalEntry Entry, bool Started, IReadOnlyList<int> MovedTaskItemIds)> GetOrStartDayAsync(DateOnly date, int offsetMinutes)
    {
        var (entry, created) = await GetOrCreateAsync(date);
        IReadOnlyList<int> moved = [];

        if (date == UserDateHelper.GetUserToday(DateTime.UtcNow, offsetMinutes))
        {
            moved = await _journalRepo.CarryForwardIncompleteTasksAsync(entry.Id, date);

            // Always re-read: a lost carry race returns empty but leaves unsaved moves on the tracked entity.
            entry = await _journalRepo.GetByIdAsync(entry.Id) ?? entry;
        }

        return (entry, created, moved);
    }
}
