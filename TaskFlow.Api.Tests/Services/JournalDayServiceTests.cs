using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using TaskFlow.Api.Data;
using TaskFlow.Api.Helpers;
using TaskFlow.Api.Models;
using TaskFlow.Api.Repositories;
using TaskFlow.Api.Services;
using TaskFlow.Contracts;

namespace TaskFlow.Api.Tests.Services;

public sealed class JournalDayServiceTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly TaskDbContext _context;
    private readonly JournalDayService _service;

    public JournalDayServiceTests()
    {
        _connection.Open();
        _context = new TaskDbContext(new DbContextOptionsBuilder<TaskDbContext>().UseSqlite(_connection).Options);
        _context.Database.EnsureCreated();
        _service = new JournalDayService(new JournalEntryRepository(_context));
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private static DateOnly TodayAt(int offset) => UserDateHelper.GetUserToday(DateTime.UtcNow, offset);

    /// <summary>Seeds an entry on <paramref name="date"/> with one open task linked to it.</summary>
    private async Task<TaskItem> SeedOpenTaskOnAsync(DateOnly date)
    {
        var entry = new JournalEntry { Title = "old", Date = date, CreatedAt = DateTime.UtcNow };
        var task = new TaskItem { Title = "open", Status = Status.Todo, CurrentJournalEntry = entry };
        entry.Todos.Add(task);
        _context.JournalEntries.Add(entry);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
        return task;
    }

    [Fact]
    public async Task GetOrCreateAsync_CreatesWithDefaultTitle_ThenFindsIt()
    {
        var date = new DateOnly(2031, 3, 4);

        var (first, created) = await _service.GetOrCreateAsync(date);
        var (second, createdAgain) = await _service.GetOrCreateAsync(date);

        Assert.True(created);
        Assert.Equal("Journal 03-04-2031", first.Title);
        Assert.False(createdAgain);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await _context.JournalEntries.CountAsync());
    }

    [Fact]
    public async Task GetOrCreateAsync_UsesTitleAndSummaryOverrides()
    {
        var (entry, _) = await _service.GetOrCreateAsync(new DateOnly(2031, 3, 4), "Mine", "Sum");

        Assert.Equal("Mine", entry.Title);
        Assert.Equal("Sum", entry.Summary);
    }

    [Fact]
    public async Task GetOrCreateAsync_LostRace_ReturnsWinnerWithCreatedFalse()
    {
        var date = new DateOnly(2031, 3, 4);
        var winner = new JournalEntry { Id = 7, Title = "w", Date = date };
        var repo = new Mock<IJournalEntryRepository>();
        repo.SetupSequence(r => r.GetByDateAsync(date)).ReturnsAsync((JournalEntry?)null).ReturnsAsync(winner);
        repo.Setup(r => r.AddAsync(It.IsAny<JournalEntry>())).ThrowsAsync(new DuplicateJournalDateException(date));

        var (entry, created) = await new JournalDayService(repo.Object).GetOrCreateAsync(date);

        Assert.False(created);
        Assert.Same(winner, entry);
    }

    [Fact]
    public async Task GetOrStartDayAsync_Today_CarriesOnEveryCall_EvenWhenEntryExisted()
    {
        const int offset = 0;
        var today = TodayAt(offset);
        var task = await SeedOpenTaskOnAsync(today.AddDays(-1));
        await _service.GetOrCreateAsync(today);

        var (entry, started, moved) = await _service.GetOrStartDayAsync(today, offset);
        var (_, _, movedAgain) = await _service.GetOrStartDayAsync(today, offset);

        Assert.False(started);
        Assert.Equal([task.Id], moved);
        Assert.Contains(entry.Todos, t => t.Id == task.Id);
        Assert.Empty(movedAgain);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task GetOrStartDayAsync_OtherDate_CreatesWithoutCarrying(int dayDelta)
    {
        const int offset = 0;
        var date = TodayAt(offset).AddDays(dayDelta);
        var task = await SeedOpenTaskOnAsync(TodayAt(offset).AddDays(-5));

        var (_, started, moved) = await _service.GetOrStartDayAsync(date, offset);

        Assert.True(started);
        Assert.Empty(moved);
        Assert.Equal(0, (await _context.TaskItems.AsNoTracking().SingleAsync(t => t.Id == task.Id)).MoveCount);
    }

    [Fact]
    public async Task GetOrStartDayAsync_Today_ReturnsTheReReadEntry_WhenCarryLostTheRace()
    {
        // AC 35: a lost carry race returns empty but leaves unsaved moves on the tracked entity, so the entry is re-read.
        const int offset = 0;
        var today = TodayAt(offset);
        var stale = new JournalEntry { Id = 5, Title = "stale", Date = today };
        var fresh = new JournalEntry { Id = 5, Title = "fresh", Date = today };
        var repo = new Mock<IJournalEntryRepository>();
        repo.Setup(r => r.GetByDateAsync(today)).ReturnsAsync(stale);
        repo.Setup(r => r.CarryForwardIncompleteTasksAsync(5, today)).ReturnsAsync([]);
        repo.Setup(r => r.GetByIdAsync(5)).ReturnsAsync(fresh);

        var (entry, started, moved) = await new JournalDayService(repo.Object).GetOrStartDayAsync(today, offset);

        Assert.Same(fresh, entry);
        Assert.False(started);
        Assert.Empty(moved);
    }

    [Fact]
    public async Task GetOrStartDayAsync_TodayFollowsTheOffset_AtTheDayBoundary()
    {
        // Offsets -720 and 840 are 26 hours apart, so their local dates differ by one day or two.
        var west = TodayAt(-720);
        var east = TodayAt(840);
        Assert.NotEqual(west, east);
        var task = await SeedOpenTaskOnAsync(west.AddDays(-1));

        // `west` is today at -720 but not at 840: no carry there, a carry at -720.
        var (_, _, atEast) = await _service.GetOrStartDayAsync(west, 840);
        var (_, _, atWest) = await _service.GetOrStartDayAsync(west, -720);

        Assert.Empty(atEast);
        Assert.Equal([task.Id], atWest);
    }
}
