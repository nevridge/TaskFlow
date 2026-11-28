using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Helpers;
using TaskFlow.Api.Models;
using TaskFlow.Api.Validators;
using TaskFlow.Contracts;

namespace TaskFlow.Api.Repositories;

public class JournalEntryRepository(TaskDbContext context) : IJournalEntryRepository
{
    private const int SqliteConstraintErrorCode = 19;
    private const int SqliteUniqueConstraintErrorCode = 2067;
    // SQLITE_CONSTRAINT_PRIMARYKEY: the JournalEntryTaskItem join table has a composite primary key, so a
    // concurrent duplicate link raises 1555 rather than 2067 (SQLITE_CONSTRAINT_UNIQUE, the JournalEntries.Date index).
    private const int SqlitePrimaryKeyConstraintErrorCode = 1555;
    private const int MaxAppendAttempts = 50;
    private readonly TaskDbContext _context = context;

    // NOTE: Entry.Todos is still loaded below but is no longer the source of TodoTaskItemIds: which tasks are todos
    // on a day depends on the viewer's offset and on completion times (GetTodoTaskItemIdsAsync / GetTodosForDayAsync).
    public async Task<IEnumerable<JournalEntry>> GetAllAsync() =>
        // Read-only query: AsNoTracking prevents identity map collisions on ChildTaskItems
        // when both a parent and its child are linked to the same JournalEntry.
        await _context.JournalEntries
            .AsNoTracking()
            .Include(e => e.Todos)
                .ThenInclude(t => t.ChildTaskItems)
                    .ThenInclude(c => c.CurrentJournalEntry)
            .Include(e => e.LogEntries).ThenInclude(l => l.TaskItem)
            .OrderByDescending(e => e.Date)
            .ToListAsync();

    public async Task<JournalEntry?> GetByIdAsync(int id) =>
        // Read-only query: AsNoTracking prevents identity map collisions on ChildTaskItems
        // when both a parent and its child are linked to the same JournalEntry.
        await _context.JournalEntries
            .AsNoTracking()
            .Include(e => e.Todos)
                .ThenInclude(t => t.ChildTaskItems)
                    .ThenInclude(c => c.CurrentJournalEntry)
            .Include(e => e.LogEntries).ThenInclude(l => l.TaskItem)
            .FirstOrDefaultAsync(e => e.Id == id);

    public async Task<JournalEntry?> GetByDateAsync(DateOnly date) =>
        // Read-only query: AsNoTracking prevents identity map collisions on ChildTaskItems
        // when both a parent and its child are linked to the same JournalEntry.
        await _context.JournalEntries
            .AsNoTracking()
            .Include(e => e.Todos)
                .ThenInclude(t => t.ChildTaskItems)
                    .ThenInclude(c => c.CurrentJournalEntry)
            .Include(e => e.LogEntries).ThenInclude(l => l.TaskItem)
            .FirstOrDefaultAsync(e => e.Date == date);

    public async Task<JournalEntry> AddAsync(JournalEntry entry)
    {
        entry.CreatedAt = DateTime.UtcNow;
        _context.JournalEntries.Add(entry);
        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            // The failed insert would otherwise stay tracked as Added and be re-attempted by the next
            // SaveChangesAsync on this scoped context.
            _context.Entry(entry).State = EntityState.Detached;
            throw new DuplicateJournalDateException(entry.Date);
        }

        return entry;
    }

    public async Task<IReadOnlyList<int>> CarryForwardIncompleteTasksAsync(int entryId, DateOnly userToday)
    {
        var target = await _context.JournalEntries
            .Include(e => e.Todos)
            .FirstOrDefaultAsync(e => e.Id == entryId);
        if (target is null || target.Date != userToday)
        {
            return [];
        }

        // Status != Completed intentionally includes Blocked: blocked tasks carry forward into today,
        // stay Blocked and keep BlockedReason/BlockedAt/PreviousStatus. BlockedAt never resets.
        var sources = await _context.JournalEntries
            .Include(e => e.Todos)
            .Where(e => e.Date < userToday && e.Id != entryId
                && e.Todos.Any(t => t.CurrentJournalEntryId == e.Id && t.Status != Status.Completed))
            .OrderBy(e => e.Date)
            .ToListAsync();

        var movedIds = new List<int>();
        foreach (var source in sources)
        {
            // Blocked tasks are moved too (Status != Completed); only the journal link changes, not the blocked fields.
            var tasksToMove = source.Todos
                .Where(t => t.CurrentJournalEntryId == source.Id && t.Status != Status.Completed)
                .OrderBy(t => t.Id)
                .ToList();

            foreach (var task in tasksToMove)
            {
                source.Todos.Remove(task);
                target.Todos.Add(task);
                task.CurrentJournalEntryId = target.Id;
                task.FirstTaggedDate ??= source.Date;
                task.MoveCount += 1;
                _context.TaskItemEvents.Add(new TaskItemEvent
                {
                    TaskItemId = task.Id,
                    EventType = "ReassignedToJournalDay",
                    OccurredAtUtc = DateTime.UtcNow,
                    FromJournalEntryId = source.Id,
                    ToJournalEntryId = target.Id,
                    FromJournalDate = source.Date,
                    ToJournalDate = target.Date,
                    ChangeSummary = "Automatically moved forward to the next journal day."
                });
                movedIds.Add(task.Id);
            }
        }

        if (movedIds.Count == 0)
        {
            return [];
        }

        try
        {
            await _context.SaveChangesAsync();
            return movedIds;
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex) || ex is DbUpdateConcurrencyException)
        {
            // Race condition: another request already carried these tasks forward; the whole save rolled back.
            // Any other failure propagates instead of being reported as an empty move.
            return [];
        }
    }

    public async Task UpdateAsync(JournalEntry entry)
    {
        // The entry usually arrives as the detached graph from GetByIdAsync (todos, their subtasks and log
        // entries included). Re-attaching that graph with Update() re-inserts the todo join rows (UNIQUE
        // constraint failure) and rewrites every loaded task and log row, so copy only the entry's own
        // editable fields onto the tracked row instead. Date and CreatedAt are never changed here.
        var tracked = await _context.JournalEntries.FindAsync(entry.Id)
            ?? throw new KeyNotFoundException($"Journal entry {entry.Id} was not found.");

        var now = DateTime.UtcNow;
        tracked.Title = entry.Title;
        tracked.Summary = entry.Summary;
        tracked.UpdatedAt = now;
        entry.UpdatedAt = now;

        await _context.SaveChangesAsync();
    }

    public async Task<AppendSummaryResult> AppendSummaryAsync(int id, string text)
    {
        // Compare-and-swap: the UPDATE only lands while the summary is still what the combine was built from, so two
        // appends can never both write over the same base. The loser re-reads and combines again.
        for (var attempt = 0; attempt < MaxAppendAttempts; attempt++)
        {
            // A projection, so a stale tracked entity is never read.
            var current = await _context.JournalEntries
                .AsNoTracking()
                .Where(e => e.Id == id)
                .Select(e => new { e.Summary })
                .FirstOrDefaultAsync();
            if (current is null)
            {
                return new AppendSummaryResult(AppendSummaryStatus.NotFound);
            }

            var storedSummary = current.Summary;
            var existing = string.IsNullOrWhiteSpace(storedSummary) ? string.Empty : storedSummary.TrimEnd();
            var combined = existing.Length == 0 ? text : existing + "\n\n" + text;
            if (combined.Length > AppendJournalSummaryDtoValidator.MaxSummaryLength)
            {
                return new AppendSummaryResult(AppendSummaryStatus.TooLong, existing.Length, text.Length, combined.Length);
            }

            var now = DateTime.UtcNow;
            var rows = await _context.JournalEntries
                .Where(e => e.Id == id && e.Summary == storedSummary)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.Summary, combined)
                    .SetProperty(e => e.UpdatedAt, now));
            if (rows == 1)
            {
                return new AppendSummaryResult(AppendSummaryStatus.Success);
            }
        }

        throw new InvalidOperationException($"Appending to journal entry {id} kept colliding with other writers.");
    }

    public async Task DeleteAsync(int id)
    {
        var entry = await _context.JournalEntries.FindAsync(id);
        if (entry is null)
        {
            return;
        }

        _context.JournalEntries.Remove(entry);
        await _context.SaveChangesAsync();
    }

    public async Task<IEnumerable<TaskItem>> GetTodosAsync(int entryId)
    {
        // Read-only query: AsNoTracking prevents identity map collisions on ChildTaskItems
        // when both a parent and its child are linked to the same JournalEntry.
        var entry = await _context.JournalEntries
            .AsNoTracking()
            .Include(e => e.Todos)
                .ThenInclude(t => t.ChildTaskItems)
                    .ThenInclude(c => c.CurrentJournalEntry)
            .Include(e => e.Todos).ThenInclude(t => t.Project)
            .Include(e => e.Todos).ThenInclude(t => t.ChildTaskItems).ThenInclude(c => c.Project)
            .FirstOrDefaultAsync(e => e.Id == entryId);
        return entry?.Todos.Where(t => t.CurrentJournalEntryId == entryId) ?? [];
    }

    // CompletedAt is TEXT in SQLite and its stored format is not uniform (EF writes 7 fractional digits, the
    // backfill migration wrote 3, older rows may have none), so a raw text comparison at an exact boundary can
    // misorder ("...:00" sorts before "...:00.0000000"). The SQL range is therefore widened by a minute on each
    // side as a coarse prefilter, and the exact decision is taken in memory on the parsed DateTime.
    private static readonly TimeSpan SqlRangePadding = TimeSpan.FromMinutes(1);

    public async Task<JournalDayTodos?> GetTodosForDayAsync(int entryId, int? offsetMinutes)
    {
        var entryDate = await _context.JournalEntries
            .AsNoTracking()
            .Where(e => e.Id == entryId)
            .Select(e => (DateOnly?)e.Date)
            .FirstOrDefaultAsync();
        if (entryDate is null)
        {
            return null;
        }

        var (startUtc, endUtc) = JournalDayRule.GetUtcRange(entryDate.Value, offsetMinutes);

        // Read-only query: AsNoTracking prevents identity map collisions when a parent and its child are both
        // rows of the same day (the parent's ChildTaskItems would otherwise clash with the child row itself).
        var candidates = await _context.TaskItems
            .AsNoTracking()
            .Include(t => t.Project)
            .Include(t => t.Goal)
            .Include(t => t.CurrentJournalEntry)
            .Include(t => t.ParentTaskItem)
            .Include(t => t.ChildTaskItems)
            // Split so the children collection does not multiply the parent rows (and their joined project/entry columns).
            .AsSplitQuery()
            .Where(JournalDayRule.OnDayPredicate(entryId, startUtc - SqlRangePadding, endUtc + SqlRangePadding))
            .OrderBy(t => t.Id)
            .ToListAsync();

        var tasks = candidates
            .Where(t => JournalDayRule.GetAttributedDay(t, t.CurrentJournalEntry?.Date, offsetMinutes) == entryDate)
            .ToList();
        return new JournalDayTodos(entryDate.Value, tasks);
    }

    public async Task<IReadOnlyDictionary<int, List<int>>> GetTodoTaskItemIdsAsync(
        IReadOnlyCollection<(int EntryId, DateOnly Date)> entries, int? offsetMinutes)
    {
        var result = new Dictionary<int, List<int>>();
        var entryIdByDate = new Dictionary<DateOnly, int>();
        var dateByEntryId = new Dictionary<int, DateOnly>();
        foreach (var (entryId, date) in entries)
        {
            result[entryId] = [];
            entryIdByDate.TryAdd(date, entryId);
            dateByEntryId[entryId] = date;
        }

        if (entries.Count == 0)
        {
            return result;
        }

        var ids = dateByEntryId.Keys.ToList();
        var ranges = dateByEntryId.Values.Select(d => JournalDayRule.GetUtcRange(d, offsetMinutes)).ToList();
        // Distinct days have disjoint ranges, so one spanning range covers them all; the exact day is decided below.
        var lo = ranges.Min(r => r.StartUtc) - SqlRangePadding;
        var hi = ranges.Max(r => r.EndUtc) + SqlRangePadding;

        // One query for the linked branch and the completed branch together. Roots and subtasks alike: the ids equal
        // the rows GetTodosForDayAsync returns for the day.
        var rows = await _context.TaskItems
            .AsNoTracking()
            .Where(t => (t.CurrentJournalEntryId != null && ids.Contains(t.CurrentJournalEntryId.Value)
                        && !(t.Status == Status.Completed && t.CompletedAt != null))
                    || (t.Status == Status.Completed && t.CompletedAt != null && t.CompletedAt >= lo && t.CompletedAt < hi))
            .OrderBy(t => t.Id)
            .ToListAsync();

        foreach (var task in rows)
        {
            DateOnly? linkedDate = task.CurrentJournalEntryId is { } linkedId && dateByEntryId.TryGetValue(linkedId, out var d)
                ? d
                : null;
            var day = JournalDayRule.GetAttributedDay(task, linkedDate, offsetMinutes);
            if (day is { } attributed && entryIdByDate.TryGetValue(attributed, out var targetEntryId))
            {
                result[targetEntryId].Add(task.Id);
            }
        }

        return result;
    }

    public async Task<PlanCompletedDetails?> GetPlanCompletedDetailsAsync(int entryId, int taskItemId)
    {
        var entryDate = await _context.JournalEntries
            .AsNoTracking()
            .Where(e => e.Id == entryId)
            .Select(e => (DateOnly?)e.Date)
            .FirstOrDefaultAsync();
        if (entryDate is null)
        {
            return null;
        }

        var task = await _context.TaskItems
            .AsNoTracking()
            .Where(t => t.Id == taskItemId)
            .Select(t => new
            {
                t.CompletedAt,
                AssignedDate = t.CurrentJournalEntry == null ? (DateOnly?)null : t.CurrentJournalEntry.Date
            })
            .FirstOrDefaultAsync();
        return task is null ? null : new PlanCompletedDetails(task.AssignedDate, task.CompletedAt, entryDate.Value);
    }

    public async Task<bool> TodoExistsAsync(int entryId, int taskItemId)
    {
        var entry = await _context.JournalEntries
            .Include(e => e.Todos)
            .FirstOrDefaultAsync(e => e.Id == entryId);
        return entry?.Todos.Any(t => t.Id == taskItemId && t.CurrentJournalEntryId == entryId) ?? false;
    }

    public async Task<AddTodoResult> AddTodoAsync(int entryId, int taskItemId, int? timezoneOffsetMinutes = null)
    {
        var entry = await _context.JournalEntries
            .Include(e => e.Todos)
            .FirstOrDefaultAsync(e => e.Id == entryId);
        if (entry is null)
        {
            return AddTodoResult.EntryNotFound;
        }

        var task = await _context.TaskItems.FindAsync(taskItemId);
        if (task is null)
        {
            return AddTodoResult.TaskNotFound;
        }

        // A completed task with a completion time is shown on its completion day whatever its link, so linking it
        // would silently do nothing. A legacy Completed task without CompletedAt is still shown on its linked day.
        if (JournalDayRule.IsCompletionDayRow(task))
        {
            return AddTodoResult.TaskCompleted;
        }

        var today = UserDateHelper.GetUserToday(DateTime.UtcNow, timezoneOffsetMinutes);
        if (entry.Date < today)
        {
            return AddTodoResult.PastDayNotAllowed;
        }

        if (entry.Todos.Any(t => t.Id == taskItemId))
        {
            return AddTodoResult.AlreadyLinked;
        }

        // Checked last so a request that trips several rules keeps today's error. A parent is planned through its
        // subtasks; Completed subtasks do not count as open.
        if (await _context.TaskItems.AnyAsync(c => c.ParentTaskItemId == taskItemId && c.Status != Status.Completed))
        {
            return AddTodoResult.HasOpenSubtasks;
        }

        var previousEntryId = task.CurrentJournalEntryId;
        DateOnly? previousEntryDate = null;
        if (previousEntryId.HasValue && previousEntryId.Value != entryId)
        {
            var previousEntry = await _context.JournalEntries
                .Include(e => e.Todos)
                .FirstOrDefaultAsync(e => e.Id == previousEntryId.Value);
            if (previousEntry is not null)
            {
                previousEntryDate = previousEntry.Date;
                var existingLink = previousEntry.Todos.FirstOrDefault(t => t.Id == taskItemId);
                if (existingLink is not null)
                {
                    previousEntry.Todos.Remove(existingLink);
                }
            }

            task.MoveCount += 1;
        }

        task.CurrentJournalEntryId = entryId;
        task.FirstTaggedDate ??= entry.Date;

        entry.Todos.Add(task);
        _context.TaskItemEvents.Add(new TaskItemEvent
        {
            TaskItemId = task.Id,
            EventType = previousEntryId.HasValue && previousEntryId.Value != entryId ? "ReassignedToJournalDay" : "AssignedToJournalDay",
            OccurredAtUtc = DateTime.UtcNow,
            FromJournalEntryId = previousEntryId,
            ToJournalEntryId = entryId,
            FromJournalDate = previousEntryDate,
            ToJournalDate = entry.Date,
            ChangeSummary = previousEntryId.HasValue && previousEntryId.Value != entryId
                ? "Task was moved to a different journal day."
                : "Task was assigned to a journal day."
        });
        try
        {
            await _context.SaveChangesAsync();
            return AddTodoResult.Success;
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            // Race condition: another request linked the same task between our check and save.
            // Other database errors propagate rather than being reported as a link conflict.
            return AddTodoResult.AlreadyLinked;
        }
    }

    public async Task<bool> RemoveTodoAsync(int entryId, int taskItemId)
    {
        var entry = await _context.JournalEntries
            .Include(e => e.Todos)
            .FirstOrDefaultAsync(e => e.Id == entryId);
        if (entry is null)
        {
            return false;
        }

        var task = entry.Todos.FirstOrDefault(t => t.Id == taskItemId);
        if (task is null)
        {
            return false;
        }

        entry.Todos.Remove(task);
        if (task.CurrentJournalEntryId == entryId)
        {
            task.CurrentJournalEntryId = null;
        }
        _context.TaskItemEvents.Add(new TaskItemEvent
        {
            TaskItemId = task.Id,
            EventType = "RemovedFromJournalDay",
            OccurredAtUtc = DateTime.UtcNow,
            FromJournalEntryId = entryId,
            FromJournalDate = entry.Date,
            ChangeSummary = "Task was removed from the journal day."
        });
        await _context.SaveChangesAsync();
        return true;
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex) =>
        (ex.InnerException is SqliteException sqliteEx
            && sqliteEx.SqliteErrorCode == SqliteConstraintErrorCode
            && sqliteEx.SqliteExtendedErrorCode is SqliteUniqueConstraintErrorCode or SqlitePrimaryKeyConstraintErrorCode)
        || ex.InnerException?.Message.Contains("JournalEntries.Date", StringComparison.OrdinalIgnoreCase) == true;
}
