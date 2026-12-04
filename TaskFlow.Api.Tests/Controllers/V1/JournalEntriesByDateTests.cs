using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TaskFlow.Api.Data;
using TaskFlow.Api.Helpers;
using TaskFlow.Api.Models;
using TaskFlow.Api.Tests.Infrastructure;
using TaskFlow.Contracts;

namespace TaskFlow.Api.Tests.Controllers.V1;

/// <summary>
/// POST and GET <c>JournalEntries/by-date/{date}</c> over the real HTTP pipeline: routing, body and date binding,
/// status codes, the carry decision and the concurrent-start race. Each test gets its own database.
/// </summary>
public sealed class JournalEntriesByDateTests : IAsyncDisposable
{
    private readonly ApiVersioningFactory _factory = new();
    private readonly HttpClient _client;

    public JournalEntriesByDateTests()
    {
        _client = _factory.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly TodayAt(int offset) => UserDateHelper.GetUserToday(DateTime.UtcNow, offset);

    private static string Url(DateOnly date) => $"/api/v1/JournalEntries/by-date/{date:yyyy-MM-dd}";

    private Task<HttpResponseMessage> StartAsync(DateOnly date, int offset) =>
        _client.PostAsJsonAsync(Url(date), new { timezoneOffsetMinutes = offset }, Ct);

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private async Task<T> WithDbAsync<T>(Func<TaskDbContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<TaskDbContext>());
    }

    private static readonly DateTime BlockedAtStamp = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private async Task<int> SeedOpenTaskOnAsync(DateOnly date, Status status = Status.Todo)
    {
        return await WithDbAsync(async db =>
        {
            var entry = new JournalEntry { Title = "old", Date = date, CreatedAt = DateTime.UtcNow };
            var task = new TaskItem { Title = "open", Status = status, CurrentJournalEntry = entry };
            if (status == Status.Blocked)
            {
                task.BlockedReason = "waiting";
                task.BlockedAt = BlockedAtStamp;
                task.PreviousStatus = Status.InProgress;
            }
            entry.Todos.Add(task);
            db.JournalEntries.Add(entry);
            await db.SaveChangesAsync(Ct);
            return task.Id;
        });
    }

    private Task<int> EntryCountAsync() =>
        WithDbAsync(db => Task.FromResult(db.JournalEntries.Count()));

    [Theory]
    [InlineData(-720)]
    [InlineData(840)]
    public async Task Post_NewDay_Returns201WithStartedAndDefaultTitle(int offset)
    {
        var today = TodayAt(offset);

        using var response = await StartAsync(today, offset);
        var body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(body.GetProperty("started").GetBoolean());
        Assert.Equal(0, body.GetProperty("movedCount").GetInt32());
        Assert.Empty(body.GetProperty("movedTaskItemIds").EnumerateArray());
        Assert.Equal($"Journal {today:MM-dd-yyyy}", body.GetProperty("entry").GetProperty("title").GetString());
        Assert.EndsWith($"/JournalEntries/{body.GetProperty("entry").GetProperty("id").GetInt32()}", response.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task Post_ExistingToday_Returns200AndCarriesOpenAndBlockedTasks_LeavingCompleted()
    {
        const int offset = 0;
        var today = TodayAt(offset);
        var openId = await SeedOpenTaskOnAsync(today.AddDays(-2));
        var blockedId = await SeedOpenTaskOnAsync(today.AddDays(-1), Status.Blocked);
        var doneId = await SeedOpenTaskOnAsync(today.AddDays(-3), Status.Completed);
        (await StartAsync(today.AddDays(1), offset)).Dispose(); // an unrelated future day must stay untouched
        await WithDbAsync(async db =>
        {
            db.JournalEntries.Add(new JournalEntry { Title = "t", Date = today, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        using var response = await StartAsync(today, offset);
        var body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(body.GetProperty("started").GetBoolean());
        var moved = body.GetProperty("movedTaskItemIds").EnumerateArray().Select(e => e.GetInt32()).Order().ToList();
        Assert.Equal(new[] { openId, blockedId }.Order(), moved);
        Assert.Equal(2, body.GetProperty("movedCount").GetInt32());
        Assert.Equal(moved, body.GetProperty("entry").GetProperty("todoTaskItemIds").EnumerateArray().Select(e => e.GetInt32()).Order());
        Assert.DoesNotContain(doneId, moved);

        var blocked = await WithDbAsync(db => Task.FromResult(db.TaskItems.Single(t => t.Id == blockedId)));
        Assert.Equal(Status.Blocked, blocked.Status);
        Assert.Equal("waiting", blocked.BlockedReason);
        Assert.Equal(BlockedAtStamp, blocked.BlockedAt);
        Assert.Equal(Status.InProgress, blocked.PreviousStatus);

        using var again = await StartAsync(today, offset);
        Assert.Equal(0, (await BodyAsync(again)).GetProperty("movedCount").GetInt32());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task Post_OtherDay_CreatesWithoutMovingTasks(int dayDelta)
    {
        const int offset = 0;
        var taskId = await SeedOpenTaskOnAsync(TodayAt(offset).AddDays(-4));

        using var response = await StartAsync(TodayAt(offset).AddDays(dayDelta), offset);
        var body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(0, body.GetProperty("movedCount").GetInt32());
        Assert.Equal(0, await WithDbAsync(db => Task.FromResult(db.TaskItems.Single(t => t.Id == taskId).MoveCount)));
    }

    [Fact]
    public async Task Post_RepeatedForSameDate_Returns200AndKeepsOneEntry()
    {
        var date = TodayAt(0).AddDays(3);

        using var first = await StartAsync(date, 0);
        using var second = await StartAsync(date, 0);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.False((await BodyAsync(second)).GetProperty("started").GetBoolean());
        Assert.Equal(1, await EntryCountAsync());
    }

    [Fact]
    public async Task Post_ConcurrentStartsForMissingToday_BothSucceed_OneStarts_TasksMoveOnce()
    {
        const int offset = 0;
        var today = TodayAt(offset);
        var taskId = await SeedOpenTaskOnAsync(today.AddDays(-1));

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => StartAsync(today, offset)));
        var bodies = await Task.WhenAll(responses.Select(BodyAsync));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, r.StatusCode.ToString()));
        Assert.Single(bodies, b => b.GetProperty("started").GetBoolean());
        Assert.Equal(1, bodies.Sum(b => b.GetProperty("movedTaskItemIds").EnumerateArray().Count(e => e.GetInt32() == taskId)));
        Assert.Equal(2, await EntryCountAsync());
        Assert.Equal(1, await WithDbAsync(db => Task.FromResult(db.TaskItems.Single(t => t.Id == taskId).MoveCount)));
    }

    [Fact]
    public async Task Post_WithoutBody_Returns400()
    {
        using var response = await _client.PostAsync(Url(TodayAt(0)), null, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await EntryCountAsync());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"timezoneOffsetMinutes\":null}")]
    [InlineData("{\"timezoneOffsetMinutes\":-721}")]
    [InlineData("{\"timezoneOffsetMinutes\":841}")]
    public async Task Post_MissingOrOutOfRangeOffset_Returns400_AndCreatesNothing(string json)
    {
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        using var response = await _client.PostAsync(Url(TodayAt(0)), content, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await EntryCountAsync());
    }

    [Fact]
    public async Task InvalidDateSegment_Returns400OnPostAndGet_AndCreatesNothing()
    {
        using var post = await _client.PostAsJsonAsync("/api/v1/JournalEntries/by-date/not-a-date", new { timezoneOffsetMinutes = 0 }, Ct);
        using var get = await _client.GetAsync("/api/v1/JournalEntries/by-date/not-a-date", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, get.StatusCode);
        Assert.Equal(0, await EntryCountAsync());
    }

    [Fact]
    public async Task Get_MissingDay_Returns404_AndCreatesNothing()
    {
        using var response = await _client.GetAsync(Url(TodayAt(0)), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await EntryCountAsync());
    }

    [Fact]
    public async Task Get_OutOfRangeOffset_Returns400()
    {
        using var response = await _client.GetAsync($"{Url(TodayAt(0))}?timezoneOffsetMinutes=841", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Get_TodayWithOldOpenTasks_ReturnsEntryAndMovesNothing()
    {
        const int offset = 0;
        var today = TodayAt(offset);
        var taskId = await SeedOpenTaskOnAsync(today.AddDays(-1));
        await WithDbAsync(async db =>
        {
            db.JournalEntries.Add(new JournalEntry { Title = "t", Date = today, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        using var response = await _client.GetAsync($"{Url(today)}?timezoneOffsetMinutes={offset}", Ct);
        var body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(body.GetProperty("todoTaskItemIds").EnumerateArray());
        Assert.Equal(0, await WithDbAsync(db => Task.FromResult(db.TaskItems.Single(t => t.Id == taskId).MoveCount)));
    }

    [Fact]
    public async Task Get_TodoIdsAreAttributedWithTheQueryOffset_NotUtc_AndNothingMoves()
    {
        // A task completed at 11:00 UTC the day before is on the local day at offset 840 (UTC+14), not on the UTC day.
        const int offset = 840;
        var today = TodayAt(offset);
        var completedAt = DateTime.SpecifyKind(today.AddDays(-1).ToDateTime(new TimeOnly(11, 0)), DateTimeKind.Utc);
        var taskId = await WithDbAsync(async db =>
        {
            db.JournalEntries.Add(new JournalEntry { Title = "t", Date = today, CreatedAt = DateTime.UtcNow });
            db.TaskItems.Add(new TaskItem { Title = "done", Status = Status.Completed, CompletedAt = completedAt });
            await db.SaveChangesAsync(Ct);
            return db.TaskItems.Single().Id;
        });
        var openId = await SeedOpenTaskOnAsync(today.AddDays(-2));

        using var response = await _client.GetAsync($"{Url(today)}?timezoneOffsetMinutes={offset}", Ct);
        var body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var ids = body.GetProperty("todoTaskItemIds").EnumerateArray().Select(e => e.GetInt32()).ToList();
        Assert.Contains(taskId, ids);
        Assert.DoesNotContain(openId, ids);
        Assert.Equal(0, await WithDbAsync(db => Task.FromResult(db.TaskItems.Single(t => t.Id == openId).MoveCount)));
    }

    [Fact]
    public async Task Post_TodoIdsInResponse_AreAttributedWithTheRequestOffset_NotUtc()
    {
        // Probe, AC 7: a task completed at 11:00 UTC the day before is on the local day at offset 840 (UTC+14), not on the UTC day.
        const int offset = 840;
        var today = TodayAt(offset);
        var completedAt = DateTime.SpecifyKind(today.AddDays(-1).ToDateTime(new TimeOnly(11, 0)), DateTimeKind.Utc);
        var taskId = await WithDbAsync(async db =>
        {
            var task = new TaskItem { Title = "done", Status = Status.Completed, CompletedAt = completedAt };
            db.TaskItems.Add(task);
            await db.SaveChangesAsync(Ct);
            return task.Id;
        });

        using var response = await StartAsync(today, offset);
        var body = await BodyAsync(response);

        Assert.Contains(taskId, body.GetProperty("entry").GetProperty("todoTaskItemIds").EnumerateArray().Select(e => e.GetInt32()));
    }

    [Fact]
    public async Task RemovedCreateRoute_IsRejected_AndCreatesNothing()
    {
        using var response = await _client.PostAsJsonAsync(
            "/api/v1/JournalEntries", new { title = "t", date = $"{TodayAt(0):yyyy-MM-dd}", timezoneOffsetMinutes = 0 }, Ct);

        Assert.True(response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, response.StatusCode.ToString());
        Assert.Equal(0, await EntryCountAsync());
    }

    [Fact]
    public async Task RemovedCarryForwardRoute_Returns404_AndMovesNothing()
    {
        var today = TodayAt(0);
        var taskId = await SeedOpenTaskOnAsync(today.AddDays(-1));
        var todayId = await WithDbAsync(async db =>
        {
            var entry = new JournalEntry { Title = "t", Date = today, CreatedAt = DateTime.UtcNow };
            db.JournalEntries.Add(entry);
            await db.SaveChangesAsync(Ct);
            return entry.Id;
        });

        using var response = await _client.PostAsJsonAsync(
            $"/api/v1/JournalEntries/{todayId}/carry-forward", new { timezoneOffsetMinutes = 0 }, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await WithDbAsync(db => Task.FromResult(db.TaskItems.Single(t => t.Id == taskId).MoveCount)));
    }

    [Fact]
    public async Task GetAndPost_ReturnTheDaysLogEntries()
    {
        var date = TodayAt(0).AddDays(-1);
        await WithDbAsync(async db =>
        {
            var entry = new JournalEntry { Title = "t", Date = date, CreatedAt = DateTime.UtcNow };
            entry.LogEntries.Add(new JournalLogEntry { Content = "a log line", CreatedAt = DateTime.UtcNow });
            db.JournalEntries.Add(entry);
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        using var get = await _client.GetAsync($"{Url(date)}?timezoneOffsetMinutes=0", Ct);
        using var post = await StartAsync(date, 0);

        var read = (await BodyAsync(get)).GetProperty("logEntries").EnumerateArray().Single();
        Assert.Equal("a log line", read.GetProperty("content").GetString());
        var started = (await BodyAsync(post)).GetProperty("entry").GetProperty("logEntries").EnumerateArray().Single();
        Assert.Equal("a log line", started.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Post_AfterATodoCreatedTheDay_ReturnsThatEntry_AndKeepsOne()
    {
        var date = TodayAt(0).AddDays(2);
        using var todo = await _client.PostAsJsonAsync(
            "/api/v1/TaskItems", new { title = "first todo", status = "todo", journalDate = date, timezoneOffsetMinutes = 0 }, Ct);
        Assert.Equal(HttpStatusCode.Created, todo.StatusCode);
        var taskId = (await BodyAsync(todo)).GetProperty("id").GetInt32();

        using var response = await StartAsync(date, 0);
        var body = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(body.GetProperty("started").GetBoolean());
        Assert.Contains(taskId, body.GetProperty("entry").GetProperty("todoTaskItemIds").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(1, await EntryCountAsync());
    }

    [Fact]
    public async Task ByIdRoute_StillResolvesBesideByDate()
    {
        using var started = await StartAsync(TodayAt(0).AddDays(2), 0);
        var id = (await BodyAsync(started)).GetProperty("entry").GetProperty("id").GetInt32();

        using var byId = await _client.GetAsync($"/api/v1/JournalEntries/{id}", Ct);

        Assert.Equal(HttpStatusCode.OK, byId.StatusCode);
    }
}
