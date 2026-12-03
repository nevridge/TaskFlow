using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using ModelContextProtocol;
using TaskFlow.Mcp.Api;
using TaskFlow.Mcp.Tools;

namespace TaskFlow.Mcp.Tests;

public class JournalToolsTests
{
    private static JournalTools Tools(StubHandler handler) => new(Fixtures.Client(handler), Fixtures.Time());

    [Fact]
    public async Task GetJournal_ShowsPlannedTasksLogsAndNotes_ForAnExistingEntry()
    {
        var logs = new object[]
        {
            new { id = 1, content = "Kicked off the spec", journalEntryId = 3, createdAt = "2026-10-09T16:30:00Z", taskItemId = 5, linkedTaskTitle = "Spec", linkedTaskDeleted = false },
        };
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09", "Busy day", logs)))
            .Get("JournalEntries/3/todos", new[] { Fixtures.Task(5, "Spec", priority: "High") })
            .Get("JournalEntries/3/notes", new[] { new { id = 1, content = "Remember the demo", createdAt = "2026-10-09T15:00:00Z" } })
            .Get("TaskItems", new[] { Fixtures.Task(5, "Spec", priority: "High", projectId: 7, projectName: "Apollo") });

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Journal 2026-10-09 (entry #3) - today")
            .And.Contain("Summary: Busy day")
            .And.Contain("Planned tasks (1):").And.Contain("#5 [High/Todo] Spec")
            .And.Contain("09:30 Kicked off the spec [task #5 | Apollo | High]")
            .And.Contain("Remember the demo");
        handler.Requests.Where(r => r.Method == HttpMethod.Post).Select(r => r.Path).Should().Equal("JournalEntries/by-date/2026-10-09");
    }

    private static object LinkedLog(int id, int? taskId, bool deleted = false) =>
        new { id, content = "Did work", journalEntryId = 3, createdAt = "2026-10-09T16:30:00Z", taskItemId = taskId, linkedTaskTitle = "T", linkedTaskDeleted = deleted };

    private static StubHandler LogHandler(object[] logs, Action<StubHandler>? tasks = null)
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09", null, logs)))
            .Get("JournalEntries/3/todos", Array.Empty<object>())
            .Get("JournalEntries/3/notes", Array.Empty<object>());
        tasks?.Invoke(handler);
        return handler;
    }

    [Fact]
    public async Task GetJournal_LinkedTaskWithoutProject_OmitsProjectSegment()
    {
        var handler = LogHandler([LinkedLog(1, 5)], h => h.Get("TaskItems", new[] { Fixtures.Task(5, "Spec", priority: "High") }));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Did work [task #5 | High]");
    }

    [Fact]
    public async Task GetJournal_LinkedTaskNotInList_ShowsBareTaskId()
    {
        var handler = LogHandler([LinkedLog(1, 99)], h => h.Get("TaskItems", new[] { Fixtures.Task(5, "Spec") }));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Did work [task #99]").And.NotContain("Note: task details unavailable");
    }

    [Fact]
    public async Task GetJournal_DeletedLink_KeepsDeletedMarkerEvenWhenIdIsInList()
    {
        var handler = LogHandler([LinkedLog(1, 5, deleted: true)], h => h.Get("TaskItems", new[] { Fixtures.Task(5, "Spec", projectName: "Apollo") }));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Did work [task #5, deleted]").And.NotContain("Apollo");
    }

    [Fact]
    public async Task GetJournal_LogWithoutLinkedTask_IsUnchanged()
    {
        var handler = LogHandler([LinkedLog(1, null)], h => h.Get("TaskItems", new[] { Fixtures.Task(5, "Spec") }));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("09:30 Did work").And.NotContain("[task");
    }

    [Fact]
    public async Task GetJournal_LinkedLogs_MakeNoExtraTaskRequests()
    {
        var handler = LogHandler([LinkedLog(1, 5), LinkedLog(2, 6)], h => h.Get("TaskItems", new[] { Fixtures.Task(5, "A"), Fixtures.Task(6, "B") }));

        await Tools(handler).GetJournal();

        handler.Requests.Count(r => r.Path.StartsWith("TaskItems", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task GetJournal_TaskItemsFails_LinkedLinesAreBareAndJournalStillReturns()
    {
        var handler = LogHandler([LinkedLog(1, 5)], h => h.On(HttpMethod.Get, "TaskItems", status: HttpStatusCode.InternalServerError));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Did work [task #5]").And.Contain("Log (1):").And.Contain("Note: task details unavailable for linked log lines (");
    }

    [Fact]
    public async Task GetJournal_TaskItemsTimesOut_LinkedLinesAreBare()
    {
        var handler = LogHandler([LinkedLog(1, 5)], h => h.Fail(HttpMethod.Get, "TaskItems", new TaskCanceledException("timeout")));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Did work [task #5]");
    }

    [Fact]
    public async Task GetJournal_TaskItemsBadJson_LinkedLinesAreBare()
    {
        var handler = LogHandler([LinkedLog(1, 5)], h => h.Get("TaskItems", "not json"));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Did work [task #5]");
    }

    [Fact]
    public async Task GetJournal_BlankProjectAndPriority_OmitsBothSegments()
    {
        var handler = LogHandler(
            [LinkedLog(1, 5), LinkedLog(2, 6)],
            h => h.Get("TaskItems", new[] { Fixtures.Task(5, "A", priority: "", projectName: "  "), Fixtures.Task(6, "B", priority: "", projectName: "Apollo") }));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Did work [task #5]").And.Contain("Did work [task #6 | Apollo]");
    }

    [Fact]
    public async Task GetJournal_ProjectNameWithPipeAndBracket_IsRenderedVerbatim()
    {
        var handler = LogHandler([LinkedLog(1, 5)], h => h.Get("TaskItems", new[] { Fixtures.Task(5, "A", priority: "High", projectName: "R|D [x]") }));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Did work [task #5 | R|D [x] | High]");
    }

    [Fact]
    public async Task GetJournal_PlannedBlockedTask_ShowsReasonAndDuration()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("JournalEntries/3/todos", new[]
            {
                Fixtures.Task(5, "Spec", status: "Blocked", priority: "High", blockedReason: "On vendor", blockedAt: "2026-10-05T10:00:00Z"),
                Fixtures.Task(6, "Plain"),
            })
            .Get("JournalEntries/3/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("#5 [High/Blocked] Spec | blocked: On vendor (4d)").And.Contain("#6 [Low/Todo] Plain");
        text.Should().NotContain("#6 [Low/Todo] Plain |");
    }

    private const string TodayPath = "JournalEntries/by-date/2026-10-09";

    [Fact]
    public async Task GetJournal_Today_StartsTheDayWithOneCall_AndSendsTheOffset()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), started: true), HttpStatusCode.Created)
            .Get("JournalEntries/8/todos", Array.Empty<object>())
            .Get("JournalEntries/8/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());

        var text = await Tools(handler).GetJournal();

        handler.BodyOf(HttpMethod.Post, TodayPath).GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-420);
        handler.Requests.Should().NotContain(r => r.Path == "JournalEntries", "one by-date call replaces the list download");
        text.Should().Contain("Planned tasks: none").And.Contain("Summary: (none)").And.Contain("started the journal for 2026-10-09");
    }

    [Fact]
    public async Task GetJournal_Today_ReportsMovedTasks_WithTitlesWhereKnown()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(3, "2026-10-09"), moved: [5, 6]))
            .Get("JournalEntries/3/todos", Array.Empty<object>())
            .Get("JournalEntries/3/notes", Array.Empty<object>())
            .Get("TaskItems", new[] { Fixtures.Task(5, "Write spec") });

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Moved 2 unfinished tasks into this day from earlier days: #5 Write spec; #6.").And.NotContain("started the journal");
    }

    [Fact]
    public async Task GetJournal_Today_WithNothingStartedOrMoved_AddsNoNote()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("JournalEntries/3/todos", Array.Empty<object>())
            .Get("JournalEntries/3/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());

        var text = await Tools(handler).GetJournal();

        text.Should().NotContain("Note:").And.NotContain("Moved");
    }

    [Theory]
    [InlineData("tomorrow", "2026-10-10")]
    [InlineData("yesterday", "2026-10-08")]
    public async Task GetJournal_OtherDay_OnlyReads_WithTheOffsetInTheQuery(string date, string expected)
    {
        var handler = new StubHandler()
            .Get($"JournalEntries/by-date/{expected}", Fixtures.Journal(2, expected))
            .Get("JournalEntries/2/todos", Array.Empty<object>())
            .Get("JournalEntries/2/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());

        await Tools(handler).GetJournal(date);

        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
        handler.Sent(HttpMethod.Get, $"JournalEntries/by-date/{expected}").Single().Query.Should().Be("?timezoneOffsetMinutes=-420");
        handler.Sent(HttpMethod.Get, "JournalEntries/2/todos").Single().Query.Should().Be("?timezoneOffsetMinutes=-420");
    }

    [Fact]
    public async Task GetJournal_OtherDayWithoutAnEntry_IsANormalResultWithANextStep_AndCreatesNothing()
    {
        var handler = new StubHandler();

        var text = await Tools(handler).GetJournal("tomorrow");

        text.Should().Contain("There is no entry for 2026-10-10").And.Contain("Nothing was created. Use add_log_entry, update_journal or set_journal_todos to start that day.");
        handler.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task GetJournal_OtherDay_ABadRequestIsNotReadAsNoEntry()
    {
        var handler = new StubHandler().On(HttpMethod.Get, "JournalEntries/by-date/2026-10-10", new { message = "bad" }, HttpStatusCode.BadRequest);

        var act = () => Tools(handler).GetJournal("tomorrow");

        await act.Should().ThrowAsync<McpException>();
    }

    [Fact]
    public async Task SetJournalTodos_Today_StartsTheDayWithOneCall_AndSendsTheOffsetOnTheTodo()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), started: true), HttpStatusCode.Created)
            .Get("TaskItems", new[] { Fixtures.Task(1, "Planned") })
            .Post("JournalEntries/8/todos", status: HttpStatusCode.NoContent);

        var text = await Tools(handler).SetJournalTodos(add: [1]);

        handler.BodyOf(HttpMethod.Post, TodayPath).GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-420);
        handler.BodyOf(HttpMethod.Post, "JournalEntries/8/todos").GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-420);
        handler.Requests.Should().NotContain(r => r.Path == "JournalEntries");
        text.Should().Contain("+ #1 Planned planned for 2026-10-09").And.Contain("started the journal for 2026-10-09");
    }

    [Fact]
    public async Task SetJournalTodos_Tomorrow_StartsThatDay_ByPostingItsDate()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-10", Fixtures.Day(Fixtures.Journal(8, "2026-10-10"), started: true), HttpStatusCode.Created)
            .Get("TaskItems", new[] { Fixtures.Task(1, "Planned") })
            .Post("JournalEntries/8/todos", status: HttpStatusCode.NoContent);

        await Tools(handler).SetJournalTodos(add: [1], date: "tomorrow");

        handler.BodyOf(HttpMethod.Post, "JournalEntries/by-date/2026-10-10").GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-420);
        handler.BodyOf(HttpMethod.Post, "JournalEntries/8/todos").GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-420);
    }

    [Fact]
    public async Task SetJournalTodos_AddingToAPastDay_RefusesBeforeAnyRequest()
    {
        var handler = new StubHandler();

        var act = () => Tools(handler).SetJournalTodos(add: [1], date: "yesterday");

        var message = (await act.Should().ThrowAsync<McpException>()).Which.Message;
        message.Should().Contain("2026-10-08").And.Contain("planning onto a past day is not allowed")
            .And.Contain("Removing tasks from a past day still works").And.Contain("add_log_entry").And.Contain("update_journal").And.Contain("Nothing was saved.");
        handler.Requests.Should().BeEmpty("the refusal comes before GetTasksAsync and before any journal call");
    }

    [Fact]
    public async Task SetJournalTodos_AddAndRemoveOnAPastDay_IsRefusedWhole()
    {
        var handler = new StubHandler();

        var act = () => Tools(handler).SetJournalTodos(add: [1], remove: [2], date: "2026-10-08");

        await act.Should().ThrowAsync<McpException>().WithMessage("*past day*");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SetJournalTodos_RemovingFromAPastDay_StillWorks_WithAReadOnly()
    {
        var handler = new StubHandler()
            .Get("JournalEntries/by-date/2026-10-08", Fixtures.Journal(2, "2026-10-08"))
            .Get("TaskItems", new[] { Fixtures.Task(4, "Drop me") })
            .Delete("JournalEntries/2/todos/4");

        var text = await Tools(handler).SetJournalTodos(remove: [4], date: "yesterday");

        text.Should().Contain("- #4 Drop me removed from 2026-10-08");
        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task SetJournalTodos_PastDayCheck_UsesTheLocalDate_NotUtc()
    {
        // 02:00Z on 10-10 is still 10-09 locally at UTC-5: planning onto 10-09 is today, 10-08 is past.
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09")))
            .Get("TaskItems", new[] { Fixtures.Task(1, "Planned") })
            .Post("JournalEntries/8/todos", status: HttpStatusCode.NoContent);
        var tools = new JournalTools(Fixtures.Client(handler), Fixtures.Time(new DateTimeOffset(2026, 10, 10, 2, 0, 0, TimeSpan.Zero), -300));

        await tools.SetJournalTodos(add: [1], date: "2026-10-09");
        var act = () => tools.SetJournalTodos(add: [1], date: "2026-10-08");

        await act.Should().ThrowAsync<McpException>().WithMessage("*past day*");
    }

    [Fact]
    public async Task AddLogEntry_Today_StartsTheDay_WithTheOffset_AndReportsIt()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), started: true), HttpStatusCode.Created)
            .Post("JournalEntries/8/logs", new { id = 1, content = "Did it", journalEntryId = 8, createdAt = "2026-10-09T16:30:00Z", linkedTaskDeleted = false });

        var text = await Tools(handler).AddLogEntry("Did it");

        handler.BodyOf(HttpMethod.Post, TodayPath).GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-420);
        text.Should().Contain("Logged on 2026-10-09").And.Contain("started the journal for 2026-10-09");
    }

    [Fact]
    public async Task UpdateJournal_Today_StartsTheDay_WithTheOffset_AndReportsMovedTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), moved: [3]))
            .Post("JournalEntries/8/notes", new { id = 1, content = "A note", createdAt = "2026-10-09T16:30:00Z" });

        var text = await Tools(handler).UpdateJournal(note: "A note");

        handler.BodyOf(HttpMethod.Post, TodayPath).GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-420);
        text.Should().Contain("Journal 2026-10-09: note added.").And.Contain("Moved 1 unfinished task into this day from earlier days: #3.");
    }

    [Fact]
    public void JournalDayReport_CapsTheIdList_AndNamesTheCount()
    {
        var many = Enumerable.Range(1, 23).ToArray();
        var day = JsonSerializer.Deserialize<JournalDayDto>(JsonSerializer.Serialize(Fixtures.Day(Fixtures.Journal(3, "2026-10-09"), moved: many), TaskFlowApiClient.Json), TaskFlowApiClient.Json)!;

        var text = JournalDayReport.Build(day, Fixtures.Today)!;

        text.Should().Contain("Moved 23 unfinished tasks").And.Contain("#20").And.NotContain("#21").And.Contain("and 3 more");
    }

    [Fact]
    public void JournalDayReport_TrimsLongTitles_ThroughPreview()
    {
        var day = JsonSerializer.Deserialize<JournalDayDto>(JsonSerializer.Serialize(Fixtures.Day(Fixtures.Journal(3, "2026-10-09"), moved: [5]), TaskFlowApiClient.Json), TaskFlowApiClient.Json)!;
        var title = new string('x', 300);

        var text = JournalDayReport.Build(day, Fixtures.Today, new Dictionary<int, string> { [5] = title })!;

        text.Should().Contain("#5 " + Formatting.Preview(title, 80)).And.NotContain(title).And.NotContain("list_tasks", "every title is shown");
    }

    [Fact]
    public async Task UpdateJournal_MovedTasksShownAsIdsOnly_SayTitlesComeFromListTasks_WithoutDownloadingTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), moved: [3]))
            .Post("JournalEntries/8/notes", new { id = 1, content = "A note", createdAt = "2026-10-09T16:30:00Z" });

        var text = await Tools(handler).UpdateJournal(note: "A note");

        text.Should().Contain("#3.").And.Contain("Titles are available from list_tasks.");
        handler.Requests.Should().NotContain(r => r.Path.StartsWith("TaskItems", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AddLogEntry_WhenTheLogFailsAfterTheStart_StillReportsTheMovedTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), moved: [3, 4]))
            .Post("JournalEntries/8/logs", new { message = "Log is too long." }, HttpStatusCode.BadRequest);

        var act = () => Tools(handler).AddLogEntry("x");

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("Log is too long.").And.Contain("Moved 2 unfinished tasks").And.Contain("#3; #4");
    }

    [Fact]
    public async Task AddLogEntry_WhenTheLogFailsAndNothingMoved_KeepsTheOriginalError()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09")))
            .Post("JournalEntries/8/logs", new { message = "Log is too long." }, HttpStatusCode.BadRequest);

        var act = () => Tools(handler).AddLogEntry("x");

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("Log is too long.").And.NotContain("Moved");
    }

    [Fact]
    public async Task UpdateJournal_WhenTheSummaryReplaceFailsAfterTheStart_StillReportsTheMovedTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), moved: [3, 4]))
            .Put("JournalEntries/8", new { message = "Summary is too long." }, HttpStatusCode.BadRequest);

        var act = () => Tools(handler).UpdateJournal(summary: "x");

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("Summary is too long.").And.Contain("Moved 2 unfinished tasks").And.Contain("#3; #4");
    }

    [Fact]
    public async Task UpdateJournal_WhenTheNoteFailsAfterTheStart_StillReportsTheMovedTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), moved: [3, 4]))
            .Post("JournalEntries/8/notes", new { message = "Note is too long." }, HttpStatusCode.BadRequest);

        var act = () => Tools(handler).UpdateJournal(note: "x");

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("Note is too long.").And.Contain("Moved 2 unfinished tasks").And.Contain("#3; #4");
    }

    [Fact]
    public async Task AddLogEntry_WhenTheLogTimesOutAfterTheStart_StillReportsTheMovedTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), moved: [3, 4]))
            .Fail(HttpMethod.Post, "JournalEntries/8/logs", new TaskCanceledException());

        var act = () => Tools(handler).AddLogEntry("x");

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("did not respond in time").And.Contain("Moved 2 unfinished tasks").And.Contain("#3; #4");
    }

    [Fact]
    public async Task SetJournalTodos_WhenTheTaskListFailsAfterTheStart_StillReportsTheMovedTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(3, "2026-10-09"), moved: [9]))
            .Fail(HttpMethod.Get, "TaskItems", new HttpRequestException("connection refused"));

        var act = () => Tools(handler).SetJournalTodos(add: [9]);

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("Cannot reach the TaskFlow API").And.Contain("Moved 1 unfinished task").And.Contain("#9");
    }

    [Fact]
    public async Task GetJournal_WhenTheTodosFailAfterTheStart_StillReportsTheMovedTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), moved: [3, 4]))
            .Fail(HttpMethod.Get, "JournalEntries/8/todos", new TaskCanceledException())
            .Get("JournalEntries/8/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());

        var act = () => Tools(handler).GetJournal();

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("did not respond in time").And.Contain("Moved 2 unfinished tasks").And.Contain("#3; #4");
    }

    [Fact]
    public async Task SetJournalTodos_WhenEveryAddFails_ThrowsWithTheMovedTasksIncluded()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(3, "2026-10-09"), moved: [9]))
            .Get("TaskItems", new[] { Fixtures.Task(9, "Carried") });

        var act = () => Tools(handler).SetJournalTodos(add: [999]);

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("x #999").And.Contain("Moved 1 unfinished task into this day from earlier days: #9 Carried.");
    }

    [Fact]
    public async Task UpdateJournal_AppendRefusedAfterTheStart_StillReportsTheMovedTasks_EvenWithoutANote()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(3, "2026-10-09"), moved: [7]))
            .Post(AppendPath, new { message = "Too long." }, HttpStatusCode.BadRequest);

        var act = () => Tools(handler).UpdateJournal(summary: "x", append: true);

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("Too long.").And.Contain("Moved 1 unfinished task").And.Contain("#7");
    }

    [Fact]
    public async Task UpdateJournal_AppendTimesOutAfterTheStart_StillReportsTheMovedTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(3, "2026-10-09"), moved: [7]))
            .Fail(HttpMethod.Post, AppendPath, new TaskCanceledException());

        var act = () => Tools(handler).UpdateJournal(summary: "x", append: true);

        (await act.Should().ThrowAsync<ApiUnreachableException>()).Which.Message.Should().Contain("did not respond in time").And.Contain("#7");
    }

    [Fact]
    public async Task UpdateJournal_AppendFails5xxAfterTheStart_StillReportsTheMovedTasks()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(3, "2026-10-09"), moved: [7]))
            .On(HttpMethod.Post, AppendPath, status: HttpStatusCode.InternalServerError);

        var act = () => Tools(handler).UpdateJournal(summary: "x", append: true);

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("#7");
    }

    [Fact]
    public async Task GetJournal_NearUtcMidnight_UsesTheLocalTodayAndItsOffset()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09")))
            .Get("JournalEntries/8/todos", Array.Empty<object>())
            .Get("JournalEntries/8/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());
        var tools = new JournalTools(Fixtures.Client(handler), Fixtures.Time(new DateTimeOffset(2026, 10, 10, 2, 0, 0, TimeSpan.Zero), -300));

        await tools.GetJournal("today");

        handler.BodyOf(HttpMethod.Post, TodayPath).GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-300);
    }

    [Theory]
    [InlineData(330)]
    [InlineData(345)]
    [InlineData(-570)]
    [InlineData(-300)]
    [InlineData(-420)]
    [InlineData(-720)]
    [InlineData(840)]
    public async Task GetJournal_SendsTheLocalOffset_ForDifferentZones(int offsetMinutes)
    {
        var utc = new DateTimeOffset(2026, 10, 9, 17, 0, 0, TimeSpan.Zero);
        var localDay = DateOnly.FromDateTime(utc.ToOffset(TimeSpan.FromMinutes(offsetMinutes)).DateTime);
        var path = $"JournalEntries/by-date/{localDay:yyyy-MM-dd}";
        var handler = new StubHandler()
            .Post(path, Fixtures.Day(Fixtures.Journal(8, $"{localDay:yyyy-MM-dd}")))
            .Get("JournalEntries/8/todos", Array.Empty<object>())
            .Get("JournalEntries/8/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());
        var tools = new JournalTools(Fixtures.Client(handler), Fixtures.Time(utc, offsetMinutes));

        await tools.GetJournal();

        handler.BodyOf(HttpMethod.Post, path).GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(offsetMinutes);
    }

    [Fact]
    public async Task GetJournal_RereadsTheOffsetPerCall_AcrossADaylightSavingChange()
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31),
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 8),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1));
        var zone = TimeZoneInfo.CreateCustomTimeZone("dst", TimeSpan.FromHours(-8), "dst", "std", "day", [rule]);
        var clock = Fixtures.Time();
        clock.SetLocalTimeZone(zone);
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(8, "2026-10-09")))
            .Post("JournalEntries/by-date/2026-11-08", Fixtures.Day(Fixtures.Journal(9, "2026-11-08")))
            .Get("JournalEntries/8/todos", Array.Empty<object>())
            .Get("JournalEntries/8/notes", Array.Empty<object>())
            .Get("JournalEntries/9/todos", Array.Empty<object>())
            .Get("JournalEntries/9/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());
        var tools = new JournalTools(Fixtures.Client(handler), clock);

        await tools.GetJournal();
        var before = handler.BodyOf(HttpMethod.Post, TodayPath);
        clock.Advance(TimeSpan.FromDays(30));
        await tools.GetJournal();
        var after = handler.BodyOf(HttpMethod.Post, "JournalEntries/by-date/2026-11-08");

        before.GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-420);
        after.GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-480);
    }

    [Fact]
    public async Task JournalTools_ReadTheClockOnce_PerToolCall()
    {
        var handler = new StubHandler()
            .Post(TodayPath, Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("JournalEntries/3/todos", Array.Empty<object>())
            .Get("JournalEntries/3/notes", Array.Empty<object>())
            .Get("TaskItems", new[] { Fixtures.Task(1, "Planned") })
            .Post("JournalEntries/3/todos", status: HttpStatusCode.NoContent)
            .Post("JournalEntries/3/logs", new { id = 1, content = "x", journalEntryId = 3, createdAt = "2026-10-09T16:30:00Z" })
            .Post("JournalEntries/3/notes", new { id = 1, content = "n", createdAt = "2026-10-09T16:30:00Z" });
        var clock = new CountingTimeProvider();
        var tools = new JournalTools(Fixtures.Client(handler), clock);
        var calls = new Func<Task>[]
        {
            () => tools.GetJournal(),
            () => tools.SetJournalTodos(add: [1]),
            () => tools.AddLogEntry("x"),
            () => tools.UpdateJournal(note: "n"),
        };

        foreach (var call in calls)
        {
            clock.UtcReads = 0;
            await call();

            clock.UtcReads.Should().Be(1);
        }
    }

    private static StubHandler JournalWith(object[] todos, object[] allTasks, string date = "2026-10-09") => new StubHandler()
        .Post($"JournalEntries/by-date/{date}", Fixtures.Day(Fixtures.Journal(3, date)))
        .Get("JournalEntries/3/todos", todos)
        .Get("JournalEntries/3/notes", Array.Empty<object>())
        .Get("TaskItems", allTasks);

    private static int LineOf(string[] lines, string startsWith) =>
        Array.FindIndex(lines, l => l.StartsWith(startsWith, StringComparison.Ordinal));

    [Fact]
    public void TaskItemDto_Deserializes_ParentTitleAndOpenChildCount_WhenPresent()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Fixtures.Task(12, "Sub", parentId: 5, parentTitle: "Ship", openChildCount: 3), TaskFlowApiClient.Json);

        var dto = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(json, TaskFlowApiClient.Json)!;

        dto.ParentTitle.Should().Be("Ship");
        dto.OpenChildCount.Should().Be(3);
    }

    [Fact]
    public void TaskItemDto_Deserializes_WithDefaults_WhenFieldsAreAbsent()
    {
        const string json = """{"id":1,"title":"T","status":"Todo","priority":"Low","childTaskCount":0,"moveCount":0,"daysTagged":0}""";

        var dto = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(json, TaskFlowApiClient.Json)!;

        dto.ParentTitle.Should().BeNull();
        dto.OpenChildCount.Should().Be(0);
    }

    [Fact]
    public async Task GetJournal_SubtaskWhoseParentIsNotARow_ShowsContextHeaderAndCountsOnlyTheSubtask()
    {
        var handler = JournalWith([Fixtures.Task(12, "Changelog", parentId: 5, parentTitle: "Ship")], []);

        var text = await Tools(handler).GetJournal();

        var lines = text.Split('\n');
        text.Should().Contain("Planned tasks (1):");
        var header = LineOf(lines, "  Context: #5 Ship (not counted)");
        header.Should().BeGreaterThan(0);
        lines[header + 1].Should().StartWith("    #12 [Low/Todo] Changelog");
    }

    [Fact]
    public async Task GetJournal_ParentRowWithOpenSubtaskRow_IsAnUncountedContextLine_AndNothingIsListedTwice()
    {
        var parent = Fixtures.Task(5, "Ship", priority: "High", childTaskCount: 1, openChildCount: 1);
        var sub = Fixtures.Task(14, "Tag", parentId: 5, parentTitle: "Ship", priority: "Medium");
        var handler = JournalWith([parent, sub], []);

        var text = await Tools(handler).GetJournal();

        var lines = text.Split('\n');
        text.Should().Contain("Planned tasks (1):");
        lines[LineOf(lines, "  Context: #5 Ship (not counted)") + 1].Should().StartWith("    #14 [Medium/Todo] Tag");
        text.Should().NotContain("#5 [High");
        lines.Count(l => l.Contains("#14", StringComparison.Ordinal)).Should().Be(1);
        lines.Count(l => l.Contains("#5 ", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task GetJournal_CompletedOnlySubtaskUnderANonRowParent_IsANormalCountedRowWithNoHeader()
    {
        var handler = JournalWith([Fixtures.Task(12, "Done", status: "Completed", parentId: 5, parentTitle: "Ship")], []);

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Planned tasks (1):").And.Contain("  #12 [Low/Completed] Done").And.NotContain("Context");
    }

    [Fact]
    public async Task GetJournal_CompletedOnlySubtaskUnderARowParent_NestsUnderANormalCountedParent()
    {
        var handler = JournalWith(
            [Fixtures.Task(5, "Ship", childTaskCount: 1), Fixtures.Task(12, "Done", status: "Completed", parentId: 5, parentTitle: "Ship")],
            []);

        var text = await Tools(handler).GetJournal();

        var lines = text.Split('\n');
        text.Should().Contain("Planned tasks (2):").And.NotContain("Context");
        lines[LineOf(lines, "  #5 [Low/Todo] Ship") + 1].Should().StartWith("    #12 [Low/Completed] Done");
    }

    [Fact]
    public async Task GetJournal_SeveralSubtasksOfOneNonRowParent_ShareOneHeaderPlacedAtTheMostUrgentSubtask()
    {
        var handler = JournalWith(
            [
                Fixtures.Task(21, "Low late", parentId: 5, parentTitle: "Ship"),
                Fixtures.Task(23, "High sub", parentId: 5, parentTitle: "Ship", priority: "High", due: "2026-11-02"),
                Fixtures.Task(24, "Medium", priority: "Medium"),
                Fixtures.Task(30, "Urgent", priority: "High"),
            ],
            []);

        var text = await Tools(handler).GetJournal();

        var lines = text.Split('\n');
        text.Should().Contain("Planned tasks (4):");
        lines.Count(l => l.StartsWith("  Context:", StringComparison.Ordinal)).Should().Be(1);
        var order = new[] { "  Context: #5 Ship", "    #23 ", "    #21 ", "  #30 ", "  #24 " }.Select(p => LineOf(lines, p)).ToArray();
        order.Should().OnlyContain(i => i > 0).And.BeInAscendingOrder();
    }

    [Fact]
    public async Task GetJournal_MixedDay_CountEqualsTheCountedLines()
    {
        var handler = JournalWith(
            [
                Fixtures.Task(5, "Ship", priority: "High", openChildCount: 1),
                Fixtures.Task(14, "Tag", parentId: 5, parentTitle: "Ship"),
                Fixtures.Task(15, "Other sub", parentId: 8, parentTitle: "Other"),
                Fixtures.Task(16, "Done sub", status: "Completed", parentId: 9, parentTitle: "Third"),
                Fixtures.Task(20, "Plain"),
            ],
            []);

        var text = await Tools(handler).GetJournal();

        var taskLines = text.Split('\n').Count(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s+#\d+ \["));
        text.Should().Contain("Planned tasks (4):").And.Contain("  Context: #5 Ship (not counted)").And.Contain("  Context: #8 Other (not counted)");
        taskLines.Should().Be(4);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task GetJournal_BlankParentTitle_FallsBackToTheParentId(string? parentTitle)
    {
        var handler = JournalWith([Fixtures.Task(12, "Changelog", parentId: 5, parentTitle: parentTitle)], []);

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("  Context: #5 (not counted)");
    }

    [Fact]
    public async Task GetJournal_ParentWithOpenChildrenButNoSubtaskRowsThatDay_IsANormalRow()
    {
        var handler = JournalWith([Fixtures.Task(5, "Ship", childTaskCount: 2, openChildCount: 2)], []);

        var concise = await Tools(handler).GetJournal();
        var detailed = await Tools(handler).GetJournal(responseFormat: "detailed");

        concise.Should().Contain("Planned tasks (1):").And.Contain("  #5 [Low/Todo] Ship").And.NotContain("Context");
        detailed.Should().Contain("2 subtask(s)");
    }

    [Fact]
    public async Task GetJournal_TaskItemsFails_PlannedBlockIsUnaffected_AndOnlyTheLogLinkNoteIsAdded()
    {
        var logs = new[] { LinkedLog(1, 12) };
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09", null, logs)))
            .Get("JournalEntries/3/todos", new[] { Fixtures.Task(12, "Changelog", parentId: 5, parentTitle: "Ship") })
            .Get("JournalEntries/3/notes", Array.Empty<object>())
            .On(HttpMethod.Get, "TaskItems", status: HttpStatusCode.InternalServerError);

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Planned tasks (1):").And.Contain("  Context: #5 Ship (not counted)").And.Contain("    #12 [Low/Todo] Changelog")
            .And.Contain("Note: task details unavailable for linked log lines (")
            .And.NotContain("open subtasks could not be loaded");
        text.Split('\n').Count(l => l.StartsWith("Note:", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task GetJournal_TaskItemsTimesOut_PlannedBlockIsUnaffected_AndThereIsNoNoteWithoutLinkedLogs()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("JournalEntries/3/todos", new[] { Fixtures.Task(5, "Ship") })
            .Get("JournalEntries/3/notes", Array.Empty<object>())
            .Fail(HttpMethod.Get, "TaskItems", new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout."));

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Planned tasks (1):").And.Contain("#5").And.NotContain("Note:");
    }

    [Fact]
    public async Task GetJournal_NoRows_SaysNone()
    {
        var handler = JournalWith([], []);

        var text = await Tools(handler).GetJournal();

        text.Should().Contain("Planned tasks: none");
    }

    [Fact]
    public async Task SetJournalTodos_MixedBatch_ShowsGuidanceOnTheRefusedTask_AndAddsTheRest()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("TaskItems", new[] { Fixtures.Task(1, "Goal"), Fixtures.Task(2, "Plain") })
            .Post("JournalEntries/3/todos", new { code = "TASK_PLAN_HAS_OPEN_SUBTASKS", message = "A task with open subtasks can't be planned on a day. Plan its subtasks instead." }, HttpStatusCode.UnprocessableEntity)
            .Post("JournalEntries/3/todos", status: HttpStatusCode.NoContent);

        var text = await Tools(handler).SetJournalTodos(add: [1, 2]);

        text.Should().Contain("x #1 Goal: A task with open subtasks can't be planned on a day. Plan its subtasks instead.")
            .And.Contain("[TASK_PLAN_HAS_OPEN_SUBTASKS]")
            .And.Contain("Plan its subtasks instead, using update_task or update_tasks with journalDate")
            .And.Contain("+ #2 Plain planned for 2026-10-09");
    }

    [Fact]
    public async Task SetJournalTodos_EveryAddRefused_ThrowsWithGuidanceOnEachLine()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("TaskItems", new[] { Fixtures.Task(1, "Goal"), Fixtures.Task(2, "Done") })
            .Post("JournalEntries/3/todos", new { code = "TASK_PLAN_HAS_OPEN_SUBTASKS", message = "Has open subtasks." }, HttpStatusCode.UnprocessableEntity)
            .Post("JournalEntries/3/todos", new { code = "TASK_PLAN_COMPLETED_NOT_ALLOWED", message = "Completed." }, HttpStatusCode.UnprocessableEntity);

        var act = () => Tools(handler).SetJournalTodos(add: [1, 2]);

        var ex = (await act.Should().ThrowAsync<McpException>()).Which;
        ex.Message.Should().Contain("x #1 Goal: Has open subtasks.").And.Contain("Plan its subtasks instead")
            .And.Contain("x #2 Done: Completed.").And.Contain("A completed task cannot be planned onto a different day");
    }

    [Fact]
    public async Task SetJournalTodos_CodedUnprocessableOnRemove_UsesGuidance()
    {
        var handler = new StubHandler()
            .Get("JournalEntries/by-date/2026-10-09", Fixtures.Journal(3, "2026-10-09"))
            .Get("TaskItems", new[] { Fixtures.Task(1, "Goal"), Fixtures.Task(2, "Plain") })
            .On(HttpMethod.Delete, "JournalEntries/3/todos/1", new { code = "TASK_PLAN_COMPLETED_NOT_ALLOWED", message = "Completed." }, HttpStatusCode.UnprocessableEntity)
            .On(HttpMethod.Delete, "JournalEntries/3/todos/2", status: HttpStatusCode.NoContent);

        var text = await Tools(handler).SetJournalTodos(remove: [1, 2]);

        text.Should().Contain("x #1 Goal: Completed.").And.Contain("A completed task cannot be planned onto a different day")
            .And.Contain("- #2 Plain removed from 2026-10-09");
    }

    [Fact]
    public async Task SetJournalTodos_ConflictStillReportsAlreadyPlanned()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("TaskItems", new[] { Fixtures.Task(1, "Goal") })
            .Post("JournalEntries/3/todos", new { message = "already linked" }, HttpStatusCode.Conflict);

        var text = await Tools(handler).SetJournalTodos(add: [1]);

        text.Should().Contain("= #1 Goal was already planned for 2026-10-09");
    }

    [Fact]
    public async Task GetJournal_FetchesTaskItemsOnce_WithNoPerParentRequests()
    {
        var p1 = Fixtures.Task(5, "A");
        var p2 = Fixtures.Task(6, "B");
        var handler = JournalWith([p1, p2], [p1, p2, Fixtures.Task(12, "S1", parentId: 5), Fixtures.Task(13, "S2", parentId: 6)]);

        await Tools(handler).GetJournal();

        handler.Sent(HttpMethod.Get, "TaskItems").Should().ContainSingle();
        handler.Sent(HttpMethod.Get, "JournalEntries/3/todos").Should().ContainSingle();
        handler.Sent(HttpMethod.Get, "JournalEntries/3/notes").Should().ContainSingle();
        handler.Sent(HttpMethod.Post, "JournalEntries/by-date/2026-10-09").Should().ContainSingle();
        handler.Requests.Should().OnlyContain(r => r.Path != "JournalEntries" && !r.Path.StartsWith("TaskItems/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetJournal_TokenAlreadyCanceled_ThrowsOperationCanceledException()
    {
        var handler = JournalWith([Fixtures.Task(5, "Ship")], [Fixtures.Task(5, "Ship")]);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => Tools(handler).GetJournal(ct: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GetJournal_TodosFail_StillThrowsMcpException()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .On(HttpMethod.Get, "JournalEntries/3/todos", status: HttpStatusCode.InternalServerError)
            .Get("JournalEntries/3/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());

        var act = () => Tools(handler).GetJournal();

        await act.Should().ThrowAsync<McpException>();
    }

    [Fact]
    public async Task GetJournal_NotesFail_StillThrowsMcpException()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("JournalEntries/3/todos", Array.Empty<object>())
            .On(HttpMethod.Get, "JournalEntries/3/notes", status: HttpStatusCode.InternalServerError)
            .Get("TaskItems", Array.Empty<object>());

        var act = () => Tools(handler).GetJournal();

        await act.Should().ThrowAsync<McpException>();
    }

    [Fact]
    public async Task GetJournal_WithPlannedTasks_ReadsUtcNowOnceMoreThanWithNone()
    {
        var parent = Fixtures.Task(5, "Ship", status: "Blocked", blockedAt: "2026-10-07T10:00:00Z");
        var planned = JournalWith([parent, Fixtures.Task(6, "B"), Fixtures.Task(7, "C")], [parent, Fixtures.Task(12, "S", parentId: 5)]);
        var empty = JournalWith([], []);
        var plannedClock = new CountingTimeProvider();
        var emptyClock = new CountingTimeProvider();

        await new JournalTools(Fixtures.Client(planned), plannedClock).GetJournal();
        await new JournalTools(Fixtures.Client(empty), emptyClock).GetJournal();

        plannedClock.UtcReads.Should().Be(emptyClock.UtcReads + 1);
    }

    [Fact]
    public void Task_Detailed_ShowsSubtaskCountByDefault_AndShowChildCountFalseSuppressesIt()
    {
        var dto = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(
            System.Text.Json.JsonSerializer.Serialize(Fixtures.Task(5, "Ship", childTaskCount: 2), TaskFlowApiClient.Json), TaskFlowApiClient.Json)!;

        Formatting.Task(dto, Fixtures.Today, detailed: true).Should().Contain("2 subtask(s)");
        Formatting.Task(dto, Fixtures.Today, detailed: true, showChildCount: false).Should().NotContain("subtask(s)");
    }

    // A started today (POST by-date) with an empty day behind it.
    private static StubHandler EmptyJournalStub() => new StubHandler()
        .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), started: true), HttpStatusCode.Created)
        .Get("JournalEntries/8/todos", Array.Empty<object>())
        .Get("JournalEntries/8/notes", Array.Empty<object>())
        .Get("TaskItems", Array.Empty<object>());

    [Fact]
    public async Task GetJournal_AcceptsOtherDates_AndRejectsGarbage()
    {
        var handler = new StubHandler()
            .Get("JournalEntries/by-date/2026-10-08", Fixtures.Journal(2, "2026-10-08"))
            .Get("JournalEntries/2/todos", Array.Empty<object>())
            .Get("JournalEntries/2/notes", Array.Empty<object>())
            .Get("TaskItems", Array.Empty<object>());
        var tools = Tools(handler);

        (await tools.GetJournal("yesterday")).Should().Contain("Journal 2026-10-08 (entry #2)").And.NotContain("- today");
        await FluentActions.Awaiting(() => tools.GetJournal("last tuesday")).Should().ThrowAsync<McpException>();
    }

    [Fact]
    public async Task SetJournalTodos_AddsWithTimezoneOffset_AndReportsEachOutcome()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("TaskItems", new[] { Fixtures.Task(1, "Planned"), Fixtures.Task(2, "Already"), Fixtures.Task(3, "Old day") })
            .Post("JournalEntries/3/todos", status: HttpStatusCode.NoContent)
            .Post("JournalEntries/3/todos", new { message = "This task is already linked to the journal entry." }, HttpStatusCode.Conflict)
            .Post("JournalEntries/3/todos", new { code = "TASK_ASSIGNMENT_PAST_DAY_NOT_ALLOWED", message = "This task cannot be assigned to a past day." }, HttpStatusCode.UnprocessableEntity);

        var text = await Tools(handler).SetJournalTodos(add: [1, 2, 3]);

        text.Should().Contain("+ #1 Planned planned for 2026-10-09")
            .And.Contain("= #2 Already was already planned")
            .And.Contain("x #3 Old day: This task cannot be assigned to a past day.");
        handler.Sent(HttpMethod.Post, "JournalEntries/3/todos").Should().HaveCount(3);
        handler.BodyOf(HttpMethod.Post, "JournalEntries/3/todos").GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(-420);
    }

    [Fact]
    public async Task SetJournalTodos_Removes()
    {
        var handler = new StubHandler()
            .Get("JournalEntries/by-date/2026-10-09", Fixtures.Journal(3, "2026-10-09"))
            .Get("TaskItems", new[] { Fixtures.Task(4, "Drop me") })
            .Delete("JournalEntries/3/todos/4");

        var text = await Tools(handler).SetJournalTodos(remove: [4]);

        text.Should().Contain("- #4 Drop me removed from 2026-10-09");
        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task SetJournalTodos_Throws_WhenEverythingFails()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("TaskItems", Array.Empty<object>());

        var act = () => Tools(handler).SetJournalTodos(add: [999]);

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("x #999");
    }

    [Fact]
    public async Task SetJournalTodos_RequiresAnArgument_AndAnExistingEntryForRemovals()
    {
        var handler = new StubHandler();
        var tools = Tools(handler);

        await FluentActions.Awaiting(() => tools.SetJournalTodos()).Should().ThrowAsync<McpException>().WithMessage("*add*remove*");
        await FluentActions.Awaiting(() => tools.SetJournalTodos(remove: [1])).Should().ThrowAsync<McpException>().WithMessage("*no journal entry*");
    }

    [Fact]
    public async Task AddLogEntry_PostsTrimmedContentAndTaskLink()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Post("JournalEntries/3/logs", new { id = 1, content = "Did it", journalEntryId = 3, createdAt = "2026-10-09T17:00:00Z", taskItemId = 5, linkedTaskTitle = "Spec", linkedTaskDeleted = false }, HttpStatusCode.Created);

        var text = await Tools(handler).AddLogEntry("  Did it  ", taskId: 5);

        var body = handler.BodyOf(HttpMethod.Post, "JournalEntries/3/logs");
        body.GetProperty("content").GetString().Should().Be("Did it");
        body.GetProperty("taskItemId").GetInt32().Should().Be(5);
        text.Should().Contain("linked to task #5 Spec");
    }

    [Fact]
    public async Task AddLogEntry_RejectsBlankContent() =>
        await FluentActions.Awaiting(() => Tools(new StubHandler()).AddLogEntry(" ")).Should().ThrowAsync<McpException>();

    [Fact]
    public async Task UpdateJournal_ReplacesSummary_KeepingTheTitle_AndAppendsNotes()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Put("JournalEntries/3", Fixtures.Journal(3, "2026-10-09", "New summary"))
            .Post("JournalEntries/3/notes", new { id = 1, content = "n", createdAt = "2026-10-09T17:00:00Z" }, HttpStatusCode.Created);

        var text = await Tools(handler).UpdateJournal(summary: "New summary", note: "A note");

        var put = handler.BodyOf(HttpMethod.Put, "JournalEntries/3");
        put.GetProperty("title").GetString().Should().Be("Journal 2026-10-09");
        put.GetProperty("summary").GetString().Should().Be("New summary");
        handler.BodyOf(HttpMethod.Post, "JournalEntries/3/notes").GetProperty("content").GetString().Should().Be("A note");
        text.Should().Be("Journal 2026-10-09: summary replaced, note added.");
    }

    [Fact]
    public async Task UpdateJournal_NeedsSomethingToDo() =>
        await FluentActions.Awaiting(() => Tools(new StubHandler()).UpdateJournal()).Should().ThrowAsync<McpException>();

    private const string AppendPath = "JournalEntries/3/summary/append";

    private static StubHandler AppendHandler(string? existing, string appended = "saved") => new StubHandler()
        .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09", existing)))
        .Put("JournalEntries/3", Fixtures.Journal(3, "2026-10-09", "saved"))
        .Post(AppendPath, Fixtures.Journal(3, "2026-10-09", appended))
        .Post("JournalEntries/3/notes", new { id = 1, content = "n", createdAt = "2026-10-09T17:00:00Z" }, HttpStatusCode.Created);

    [Fact]
    public async Task UpdateJournal_Append_CallsTheAppendEndpoint_AndUsesTheReturnedEntryForTheLength()
    {
        var handler = AppendHandler("Morning: spec review.", "Morning: spec review.\n\nAfternoon: demo.");

        var text = await Tools(handler).UpdateJournal(summary: "Afternoon: demo.", append: true);

        // The API combines the texts atomically; the tool neither reads the summary nor PUTs it.
        handler.BodyOf(HttpMethod.Post, AppendPath).GetProperty("text").GetString().Should().Be("Afternoon: demo.");
        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Put);
        handler.Sent(HttpMethod.Post, "JournalEntries/by-date/2026-10-09").Should().ContainSingle();
        text.Should().Be("Appended to the journal summary for 2026-10-09 (now 39 of 10000 characters).");
    }

    [Fact]
    public async Task UpdateJournal_Append_SendsTheTrimmedText()
    {
        var handler = AppendHandler("Old text");

        await Tools(handler).UpdateJournal(summary: "  New text \n", append: true);

        handler.BodyOf(HttpMethod.Post, AppendPath).GetProperty("text").GetString().Should().Be("New text");
    }

    [Fact]
    public async Task UpdateJournal_Append_WithNoEntry_CreatesItThenAppends()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(8, "2026-10-09"), started: true), HttpStatusCode.Created)
            .Post("JournalEntries/8/summary/append", Fixtures.Journal(8, "2026-10-09", "Fresh"));

        var text = await Tools(handler).UpdateJournal(summary: "Fresh", append: true);

        handler.BodyOf(HttpMethod.Post, "JournalEntries/8/summary/append").GetProperty("text").GetString().Should().Be("Fresh");
        text.Should().Contain("started the journal for 2026-10-09");
    }

    [Fact]
    public async Task UpdateJournal_Append_WithANote_AppendsFirst_ThenAddsTheNote()
    {
        var handler = AppendHandler("Old", "Old\n\nNew");

        var text = await Tools(handler).UpdateJournal(summary: "New", note: "A note", append: true);

        handler.Requests.Where(r => r.Method != HttpMethod.Get).Select(r => r.Path).Should().Equal("JournalEntries/by-date/2026-10-09", AppendPath, "JournalEntries/3/notes");
        handler.BodyOf(HttpMethod.Post, "JournalEntries/3/notes").GetProperty("content").GetString().Should().Be("A note");
        text.Should().StartWith("Appended to the journal summary for 2026-10-09 (now 8 of 10000 characters).").And.EndWith("Note added.");
    }

    [Fact]
    public async Task UpdateJournal_Append_RefusedOverTheLimit_SkipsTheNote_RelaysTheApiText_AndHintsAppendFalse()
    {
        const string apiText = "The combined summary would be 10002 characters (existing 5000 + new 5000); the limit is 10000.";
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09", new string('a', 5000))))
            .Post(AppendPath, new { message = apiText }, HttpStatusCode.BadRequest)
            .Post("JournalEntries/3/notes", new { id = 1, content = "n", createdAt = "2026-10-09T17:00:00Z" }, HttpStatusCode.Created);

        var act = () => Tools(handler).UpdateJournal(summary: new string('b', 5000), note: "n", append: true);

        var message = (await act.Should().ThrowAsync<McpException>()).Which.Message;
        message.Should().StartWith(apiText + " Nothing was saved.").And.Contain("The note was skipped too").And.EndWith("pass append=false.");
        handler.Sent(HttpMethod.Post, "JournalEntries/3/notes").Should().BeEmpty();
        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Put);
    }

    [Fact]
    public async Task UpdateJournal_Append_RefusedWithoutANote_DoesNotMentionANote()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09", "Old")))
            .Post(AppendPath, new { message = "Too long." }, HttpStatusCode.BadRequest);

        var act = () => Tools(handler).UpdateJournal(summary: "New", append: true);

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().NotContain("note");
    }

    [Fact]
    public async Task UpdateJournal_Append_Timeout_SaysToCheckWithGetJournal()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09", "Old")))
            .Fail(HttpMethod.Post, AppendPath, new TaskCanceledException("timeout"));

        var act = () => Tools(handler).UpdateJournal(summary: "New", append: true);

        var message = (await act.Should().ThrowAsync<McpException>()).Which.Message;
        message.Should().Contain("did not respond in time").And.Contain("check with get_journal before retrying").And.NotContain("Nothing was saved");
    }

    [Fact]
    public async Task UpdateJournal_Append_Timeout_WithANote_SaysTheNoteWasSkipped()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09", "Old")))
            .Fail(HttpMethod.Post, AppendPath, new TaskCanceledException("timeout"));

        var act = () => Tools(handler).UpdateJournal(summary: "New", note: "n", append: true);

        var message = (await act.Should().ThrowAsync<McpException>()).Which.Message;
        message.Should().Contain("check with get_journal before retrying").And.Contain("The note was skipped too.");
    }

    [Fact]
    public async Task UpdateJournal_Append_ServerError_IsNotCalledARefusal_AndSkipsNothingItClaims()
    {
        var handler = new StubHandler()
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09", "Old")))
            .Post(AppendPath, new { message = "boom" }, HttpStatusCode.InternalServerError);

        var act = () => Tools(handler).UpdateJournal(summary: "New", note: "n", append: true);

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().NotContain("Nothing was saved").And.NotContain("append=false");
    }

    [Fact]
    public async Task UpdateJournal_BlankSummaryWithoutAppend_StillReplaces()
    {
        var handler = AppendHandler("Old");

        var text = await Tools(handler).UpdateJournal(summary: "");

        handler.BodyOf(HttpMethod.Put, "JournalEntries/3").GetProperty("summary").GetString().Should().BeEmpty();
        text.Should().Be("Journal 2026-10-09: summary replaced.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task UpdateJournal_AppendWithBlankSummary_IsRejected_AndSavesNothing(string? summary)
    {
        var handler = AppendHandler("Old");

        var act = () => Tools(handler).UpdateJournal(summary: summary, note: "n", append: true);

        await act.Should().ThrowAsync<McpException>().WithMessage("*append=true needs*");
        handler.Requests.Should().BeEmpty();
    }
}

public class ProjectToolsTests
{
    private static ProjectTools Tools(StubHandler handler) => new(Fixtures.Client(handler), Fixtures.Time());

    [Fact]
    public async Task ListProjects_HidesArchivedByDefault()
    {
        var handler = new StubHandler().Get("Projects", new[]
        {
            Fixtures.Project(1, "Alpha", open: 3, done: 1, description: "Main product"),
            Fixtures.Project(2, "Old", archived: true),
        });
        var tools = Tools(handler);

        var visible = await tools.ListProjects();
        var all = await tools.ListProjects(includeArchived: true);

        visible.Should().Contain("#1 Alpha - 3 open / 1 done | Main product").And.NotContain("Old");
        all.Should().Contain("#2 Old (archived)");
    }

    [Fact]
    public async Task ListProjects_WhenEmpty_PointsToSaveProject() =>
        (await Tools(new StubHandler().Get("Projects", Array.Empty<object>())).ListProjects()).Should().Contain("save_project");

    [Fact]
    public async Task SaveProject_Creates_WhenNoProjectIsGiven()
    {
        var handler = new StubHandler().Post("Projects", Fixtures.Project(4, "New"), HttpStatusCode.Created);

        var text = await Tools(handler).SaveProject(name: " New ", description: "d");

        handler.BodyOf(HttpMethod.Post, "Projects").GetProperty("name").GetString().Should().Be("New");
        text.Should().StartWith("Created project: #4 New");
    }

    [Fact]
    public async Task SaveProject_RequiresANameToCreate() =>
        await FluentActions.Awaiting(() => Tools(new StubHandler()).SaveProject()).Should().ThrowAsync<McpException>().WithMessage("*name*");

    [Fact]
    public async Task SaveProject_UpdatesOnlyPassedFields()
    {
        var handler = new StubHandler()
            .Get("Projects", new[] { Fixtures.Project(1, "Alpha", description: "Keep") })
            .Put("Projects/1", Fixtures.Project(1, "Alpha", archived: true, description: "Keep"));

        var text = await Tools(handler).SaveProject(project: "alpha", archived: true);

        var body = handler.BodyOf(HttpMethod.Put, "Projects/1");
        body.GetProperty("name").GetString().Should().Be("Alpha");
        body.GetProperty("description").GetString().Should().Be("Keep");
        body.GetProperty("isArchived").GetBoolean().Should().BeTrue();
        text.Should().StartWith("Updated project:");
    }

    [Fact]
    public async Task SaveProject_DuplicateName_SurfacesTheApiMessage()
    {
        var handler = new StubHandler().Post("Projects", new { message = "A project with this name already exists." }, HttpStatusCode.Conflict);

        var act = () => Tools(handler).SaveProject(name: "Alpha");

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("already exists");
    }

    private static readonly object[] Areas = [Fixtures.Area(3, "Work"), Fixtures.Area(4, "Home")];

    [Fact]
    public async Task SaveProject_Creates_InTheNamedArea()
    {
        var handler = new StubHandler()
            .Get("Areas", Areas)
            .Post("Projects", Fixtures.Project(5, "New", areaId: 4, areaName: "Home"), HttpStatusCode.Created);

        var text = await Tools(handler).SaveProject(name: "New", area: "home");

        handler.BodyOf(HttpMethod.Post, "Projects").GetProperty("areaId").GetInt32().Should().Be(4);
        text.Should().Contain("| area: Home");
    }

    [Fact]
    public async Task SaveProject_MovesAProjectToAnotherArea()
    {
        var handler = new StubHandler()
            .Get("Areas", Areas)
            .Get("Projects", new[] { Fixtures.Project(1, "Alpha", areaId: 3, areaName: "Work") })
            .Put("Projects/1", Fixtures.Project(1, "Alpha", areaId: 4, areaName: "Home"));

        await Tools(handler).SaveProject(project: "Alpha", area: "4");

        handler.BodyOf(HttpMethod.Put, "Projects/1").GetProperty("areaId").GetInt32().Should().Be(4);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public async Task SaveProject_WithoutArea_KeepsTheExistingArea(bool? archived)
    {
        var handler = new StubHandler()
            .Get("Projects", new[] { Fixtures.Project(1, "Alpha", areaId: 3, areaName: "Work") })
            .Put("Projects/1", Fixtures.Project(1, "Alpha", areaId: 3, areaName: "Work"));

        await Tools(handler).SaveProject(project: "Alpha", description: "d", archived: archived);

        handler.BodyOf(HttpMethod.Put, "Projects/1").GetProperty("areaId").GetInt32().Should().Be(3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("none")]
    [InlineData(" NoNe ")]
    public async Task SaveProject_EmptyOrNone_RemovesTheArea_WithoutLookingItUp(string area)
    {
        var handler = new StubHandler()
            .Get("Projects", new[] { Fixtures.Project(1, "Alpha", areaId: 3, areaName: "Work") })
            .Put("Projects/1", Fixtures.Project(1, "Alpha"));

        await Tools(handler).SaveProject(project: "Alpha", area: area);

        handler.BodyOf(HttpMethod.Put, "Projects/1").GetProperty("areaId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        handler.Sent(HttpMethod.Get, "Areas").Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, "Garden", "*No area matches 'Garden'*'Work' (#3)*")]
    [InlineData("Alpha", "o", "*ambiguous*'Work'*'Home'*")]
    public async Task SaveProject_UnknownOrAmbiguousArea_WritesNothing(string? project, string area, string expected)
    {
        var handler = new StubHandler()
            .Get("Areas", Areas)
            .Get("Projects", new[] { Fixtures.Project(1, "Alpha") });

        var act = () => Tools(handler).SaveProject(project: project, name: "Beta", area: area);

        await act.Should().ThrowAsync<McpException>().WithMessage(expected);
        handler.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task ListProjects_ShowsTheAreaBeforeTheDescription()
    {
        var handler = new StubHandler().Get("Projects", new[] { Fixtures.Project(1, "Alpha", description: "Main | product", areaId: 3, areaName: "Work") });

        (await Tools(handler).ListProjects()).Should().Contain("#1 Alpha - 0 open / 0 done | area: Work | Main | product");
    }

    [Fact]
    public async Task ProjectStatus_ShowsTheAreaUnderTheHeader()
    {
        var handler = new StubHandler()
            .Get("Projects", new[] { Fixtures.Project(1, "Alpha", areaId: 3, areaName: "Work") })
            .Get("TaskItems", Array.Empty<object>());

        var lines = (await Tools(handler).ProjectStatus("Alpha")).ReplaceLineEndings("\n").Split('\n');

        lines.Should().Equal("Project Alpha (#1): 0 open / 0 done", "Area: Work", "No open tasks.");
    }

    [Fact]
    public async Task ProjectStatus_SummarizesHealth()
    {
        var handler = new StubHandler()
            .Get("Projects", new[] { Fixtures.Project(1, "Alpha") })
            .Get("TaskItems", new[]
            {
                Fixtures.Task(1, "Late", priority: "High", due: "2026-10-01", projectId: 1, projectName: "Alpha"),
                Fixtures.Task(2, "Soon", priority: "Medium", due: "2026-10-12", projectId: 1, projectName: "Alpha"),
                Fixtures.Task(3, "Stuck", moveCount: 5, projectId: 1, projectName: "Alpha"),
                Fixtures.Task(4, "Done", status: "Completed", projectId: 1, projectName: "Alpha"),
                Fixtures.Task(5, "Elsewhere", projectId: 2, projectName: "Beta"),
            });

        var text = await Tools(handler).ProjectStatus("Alpha");

        text.Should().Contain("Project Alpha (#1): 3 open / 1 done")
            .And.Contain("Open by priority: High 1, Medium 1, Low 1")
            .And.Contain("Overdue (1):").And.Contain("#1 ")
            .And.Contain("Due in the next 7 days (1):").And.Contain("#2 ")
            .And.Contain("Stalled (moved 3+ times or tagged 7+ days) (1):").And.Contain("#3 ")
            .And.NotContain("Elsewhere");
    }

    [Fact]
    public async Task ProjectStatus_ListsBlockedSeparately_CountsThemOpen_AndDoesNotStallThem()
    {
        var handler = new StubHandler()
            .Get("Projects", new[] { Fixtures.Project(1, "Alpha") })
            .Get("TaskItems", new[]
            {
                Fixtures.Task(1, "Waiting", status: "Blocked", priority: "High", moveCount: 5, projectId: 1, projectName: "Alpha", blockedReason: "On vendor", blockedAt: "2026-10-05T10:00:00Z"),
                Fixtures.Task(2, "No reason", status: "Blocked", projectId: 1, projectName: "Alpha", blockedAt: "2026-10-09T10:00:00Z"),
                Fixtures.Task(3, "Open", projectId: 1, projectName: "Alpha"),
                Fixtures.Task(4, "Done 1", status: "Completed", projectId: 1),
                Fixtures.Task(5, "Done 2", status: "Completed", projectId: 1),
                Fixtures.Task(6, "Done 3", status: "Completed", projectId: 1),
            });

        var text = await Tools(handler).ProjectStatus("Alpha");

        text.Should().Contain("Project Alpha (#1): 3 open (2 blocked) / 3 done")
            .And.Contain("Blocked (2):")
            .And.Contain("#1 [High/Blocked] Waiting | blocked: On vendor (4d)")
            .And.Contain("#2 [Low/Blocked] No reason | blocked (<1d)")
            .And.NotContain("Stalled")
            .And.Contain("Most urgent open (3):");
    }

    [Fact]
    public async Task ProjectStatus_WithNoOpenTasks_SaysSo()
    {
        var handler = new StubHandler()
            .Get("Projects", new[] { Fixtures.Project(1, "Alpha") })
            .Get("TaskItems", Array.Empty<object>());

        (await Tools(handler).ProjectStatus("Alpha")).Should().EndWith("No open tasks.");
    }
}

public class WeeklyReviewTests
{
    /// <summary>The brief wants the goal in these three reports too, each of which reads tasks its own way.</summary>
    [Fact]
    public async Task JournalProjectStatusAndReview_ShowTheTaskGoal()
    {
        var task = Fixtures.Task(1, "Late", due: "2026-10-01", projectId: 7, projectName: "Alpha", goalId: 2, goalTitle: "Ship v1");
        var handler = new StubHandler()
            .Get("TaskItems", new[] { task })
            .Get("Projects", new[] { Fixtures.Project(7, "Alpha", open: 1) })
            .Get("JournalEntries", Array.Empty<object>())
            .Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09")))
            .Get("JournalEntries/3/todos", new[] { task })
            .Get("JournalEntries/3/notes", Array.Empty<object>())
            .Get("TaskItems/1/history", Array.Empty<object>());
        var client = Fixtures.Client(handler);

        string[] reports =
        [
            await new JournalTools(client, Fixtures.Time()).GetJournal(),
            await new ProjectTools(client, Fixtures.Time()).ProjectStatus("Alpha"),
            await new ReviewTools(client, Fixtures.Time()).WeeklyReview(),
        ];

        reports.Should().AllSatisfy(r => r.Should().Contain("project: Alpha | goal: Ship v1"));
    }

    [Fact]
    public async Task CountsCompletedAndAdded_ByLocalDateWithinTheRange()
    {
        var handler = new StubHandler()
            .Get("TaskItems", new[]
            {
                Fixtures.Task(1, "Finished this week", status: "Completed", projectId: 7, projectName: "Alpha"),
                Fixtures.Task(2, "Finished last month", status: "Completed"),
                Fixtures.Task(3, "Overdue open", due: "2026-10-01", priority: "High"),
            })
            .Get("Projects", new[] { Fixtures.Project(7, "Alpha", open: 0, done: 1) })
            .Get("JournalEntries", new[]
            {
                Fixtures.Journal(1, "2026-10-08", "Shipped the thing", [new { id = 1, content = "x", journalEntryId = 1, createdAt = "2026-10-08T18:00:00Z", linkedTaskDeleted = false }]),
                Fixtures.Journal(2, "2026-09-01", "Out of range"),
            })
            .Get("TaskItems/1/history", new[] { Fixtures.Event(1, "TaskCreated", "2026-10-05T18:00:00Z"), Fixtures.Event(1, "Completed", "2026-10-08T18:00:00Z") })
            .Get("TaskItems/2/history", new[] { Fixtures.Event(2, "TaskCreated", "2026-09-01T18:00:00Z"), Fixtures.Event(2, "Completed", "2026-09-02T18:00:00Z") })
            .Get("TaskItems/3/history", new[] { Fixtures.Event(3, "TaskCreated", "2026-10-04T18:00:00Z") });
        var tools = new ReviewTools(Fixtures.Client(handler), Fixtures.Time());

        var text = await tools.WeeklyReview();

        text.Should().StartWith("Review 2026-10-03 to 2026-10-09");
        text.Should().Contain("Completed (1):").And.Contain("Alpha (1): #1 Finished this week").And.NotContain("Finished last month");
        text.Should().Contain("Added (2):").And.Contain("No project (1): #3 Overdue open");
        text.Should().Contain("Open now: 1 (overdue 1, stalled 0)").And.Contain("Overdue:");
        text.Should().Contain("Alpha: 0 open / 1 done");
        text.Should().Contain("Journal: 1 day(s) with entries, 1 log entry").And.Contain("2026-10-08: Shipped the thing").And.NotContain("Out of range");
    }

    [Fact]
    public async Task CompletionNearMidnight_IsAttributedToTheLocalDay()
    {
        // 2026-10-10T03:00Z is still Oct 9 at UTC-7, so it belongs in a review ending Oct 9.
        var handler = new StubHandler()
            .Get("TaskItems", new[] { Fixtures.Task(1, "Late finisher", status: "Completed") })
            .Get("Projects", Array.Empty<object>())
            .Get("JournalEntries", Array.Empty<object>())
            .Get("TaskItems/1/history", new[] { Fixtures.Event(1, "Completed", "2026-10-10T03:00:00Z") });
        var tools = new ReviewTools(Fixtures.Client(handler), Fixtures.Time());

        (await tools.WeeklyReview(from: "2026-10-09", to: "2026-10-09")).Should().Contain("Completed (1):");
    }

    private static StubHandler ReviewHandler(object[] tasks, object[]? projects = null)
    {
        return new StubHandler()
            .Get("TaskItems", tasks)
            .Get("Projects", projects ?? [])
            .Get("JournalEntries", Array.Empty<object>());
    }

    [Fact]
    public async Task BlockedGroup_ListsCurrentlyBlocked_WithReasonDuration_AndOverdueInBoth()
    {
        var handler = ReviewHandler(
            [
                Fixtures.Task(1, "Waiting", status: "Blocked", priority: "High", due: "2026-10-01", projectId: 7, projectName: "Alpha", blockedReason: "On vendor", blockedAt: "2026-10-05T10:00:00Z"),
                Fixtures.Task(2, "Stuck blocked", status: "Blocked", moveCount: 6, blockedAt: "2026-10-09T10:00:00Z"),
                Fixtures.Task(3, "Plain"),
            ],
            [Fixtures.Project(7, "Alpha", open: 1, done: 0, blockedCount: 1)])
            .Get("TaskItems/1/history", Array.Empty<object>())
            .Get("TaskItems/2/history", Array.Empty<object>())
            .Get("TaskItems/3/history", Array.Empty<object>());
        var tools = new ReviewTools(Fixtures.Client(handler), Fixtures.Time());

        var text = await tools.WeeklyReview();

        text.Should().Contain("Blocked:").And.Contain("#2 [Low/Blocked] Stuck blocked | blocked (<1d)");
        System.Text.RegularExpressions.Regex.Matches(text, @"#1 \[High/Blocked\] Waiting \| blocked: On vendor \(4d\)").Should().HaveCount(2, "in Blocked and Overdue");
        text.IndexOf("Blocked:", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("Overdue:", StringComparison.Ordinal));
        text.Should().NotContain("Stalled (", "blocked tasks are not shown as stalled");
        text.Should().Contain("Open now: 3 (overdue 1, stalled 0)").And.Contain("Alpha: 1 open (1 blocked) / 0 done");
    }

    [Fact]
    public async Task BlockedGroup_IsOmitted_WhenNothingIsBlocked()
    {
        var handler = ReviewHandler([Fixtures.Task(1, "Plain")]).Get("TaskItems/1/history", Array.Empty<object>());
        var tools = new ReviewTools(Fixtures.Client(handler), Fixtures.Time());

        (await tools.WeeklyReview()).Should().NotContain("Blocked");
    }

    [Fact]
    public async Task BlockedGroup_StillListsTasksBeyondTheHistoryLookupCap()
    {
        var tasks = Enumerable.Range(1, 305)
            .Select(i => i == 1
                ? Fixtures.Task(1, "Old blocked", status: "Blocked", blockedReason: "Waiting", blockedAt: "2026-10-05T10:00:00Z")
                : Fixtures.Task(i, $"T{i}"))
            .ToArray();
        var handler = ReviewHandler(tasks);
        for (var i = 6; i <= 305; i++)
        {
            handler.Get($"TaskItems/{i}/history", Array.Empty<object>());
        }

        var text = await new ReviewTools(Fixtures.Client(handler), Fixtures.Time()).WeeklyReview();

        text.Should().Contain("Blocked:").And.Contain("#1 [Low/Blocked] Old blocked | blocked: Waiting (4d)").And.Contain("highest-id of 305 tasks");
    }

    [Fact]
    public async Task InvertedRange_IsRejected()
    {
        var tools = new ReviewTools(Fixtures.Client(new StubHandler()), Fixtures.Time());

        await FluentActions.Awaiting(() => tools.WeeklyReview(from: "2026-10-09", to: "2026-10-01"))
            .Should().ThrowAsync<McpException>().WithMessage("*after 'to'*");
    }
}
