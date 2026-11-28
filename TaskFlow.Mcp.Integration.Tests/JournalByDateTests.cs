using TaskFlow.Mcp.Integration.Tests.Infrastructure;

namespace TaskFlow.Mcp.Integration.Tests;

public sealed class JournalByDateTests : IntegrationTestBase
{
    [Fact]
    public async Task StartToday_WithPreCreatedEntry_CarriesUnfinishedTasksFromAnEarlierDay()
    {
        // Catches today's pre-created entry (planned the day before) not carrying: the gap behind #610.
        // The offsets -720 and 840 are 26 hours apart, so the same instant is two different user days.
        const int earlyOffset = -720;
        const int lateOffset = 840;
        var earlierDay = TestClock.Today(earlyOffset);
        var today = TestClock.Today(lateOffset);
        Assert.True(today > earlierDay);

        var earlier = await Client.StartJournalDayAsync(earlierDay, earlyOffset, Ct);
        Assert.True(earlier.Started);
        var preCreated = await Client.StartJournalDayAsync(today, earlyOffset, Ct);
        Assert.True(preCreated.Started);
        Assert.Equal(0, preCreated.MovedCount);

        var task = await CreateTaskAsync("Left over");
        await Client.AddJournalTodoAsync(earlier.Entry.Id, task.Id, earlyOffset, Ct);

        var started = await Client.StartJournalDayAsync(today, lateOffset, Ct);

        Assert.False(started.Started);
        Assert.Equal(preCreated.Entry.Id, started.Entry.Id);
        Assert.Equal(1, started.MovedCount);
        Assert.Equal(task.Id, Assert.Single(started.Moved));
        var reread = await Client.GetTaskAsync(task.Id, Ct);
        Assert.Equal(today, reread.CurrentJournalDate);

        var repeat = await Client.StartJournalDayAsync(today, lateOffset, Ct);
        Assert.Equal(0, repeat.MovedCount);
    }

    [Fact]
    public async Task ReadAnotherDate_WithNoEntry_ReturnsNullAndCreatesNothing()
    {
        // Catches the read route creating an entry, or a 404 surfacing as an exception.
        var other = TestClock.Today().AddDays(5);

        var entry = await Client.GetJournalDayAsync(other, TestClock.OffsetMinutes, Ct);

        Assert.Null(entry);
        Assert.Empty(await Client.GetJournalEntriesAsync(TestClock.OffsetMinutes, Ct));
    }

    [Fact]
    public async Task ReadAnotherDate_WithAnEntry_ReturnsItWithoutStartingIt()
    {
        var day = TestClock.Today().AddDays(2);
        var started = await Client.StartJournalDayAsync(day, TestClock.OffsetMinutes, Ct);

        var read = await Client.GetJournalDayAsync(day, TestClock.OffsetMinutes, Ct);

        Assert.NotNull(read);
        Assert.Equal(started.Entry.Id, read.Id);
        Assert.Equal($"Journal {day:MM-dd-yyyy}", read.Title);
    }
}
