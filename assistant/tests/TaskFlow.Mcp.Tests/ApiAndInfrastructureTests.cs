using System.ComponentModel;
using System.Net;
using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using TaskFlow.Contracts;
using TaskFlow.Mcp.Api;
using TaskFlow.Mcp.Extensions;
using TaskFlow.Mcp.Tools;

namespace TaskFlow.Mcp.Tests;

public class JournalDayClientTests
{
    private const string Entry = """{"id":3,"title":"Journal","date":"2026-10-09","createdAt":"2026-10-09T00:00:00Z","todoTaskItemIds":[],"logEntries":[]}""";

    [Fact]
    public async Task GetJournalDayAsync_ReturnsNull_OnlyForA404()
    {
        var api = Fixtures.Client(new StubHandler());

        (await api.GetJournalDayAsync(Fixtures.Today, -420, CancellationToken.None)).Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task GetJournalDayAsync_Propagates_ANon404Failure(HttpStatusCode status)
    {
        var api = Fixtures.Client(new StubHandler().On(HttpMethod.Get, "JournalEntries/by-date/2026-10-09", new { message = "x" }, status));

        var act = () => api.GetJournalDayAsync(Fixtures.Today, -420, CancellationToken.None);

        (await act.Should().ThrowAsync<TaskFlowApiException>()).Which.Status.Should().Be(status);
    }

    [Fact]
    public async Task StartJournalDayAsync_PostsTheOffsetToTheDatePath()
    {
        var handler = new StubHandler().Post("JournalEntries/by-date/2026-10-09", Fixtures.Day(Fixtures.Journal(3, "2026-10-09"), started: true), HttpStatusCode.Created);

        var day = await Fixtures.Client(handler).StartJournalDayAsync(Fixtures.Today, 840, CancellationToken.None);

        handler.BodyOf(HttpMethod.Post, "JournalEntries/by-date/2026-10-09").GetProperty("timezoneOffsetMinutes").GetInt32().Should().Be(840);
        day.Started.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData(""","movedTaskItemIds":null""")]
    public async Task JournalDayDto_ReadsAMissingOrNullMovedList_AsEmpty(string movedJson)
    {
        var json = $$"""{"entry":{{Entry}},"started":false,"movedCount":0{{movedJson}}}""";
        var handler = new StubHandler().Post("JournalEntries/by-date/2026-10-09", json);

        var day = await Fixtures.Client(handler).StartJournalDayAsync(Fixtures.Today, -420, CancellationToken.None);

        day.Moved.Should().BeEmpty();
    }

    [Fact]
    public async Task JournalReads_SendTheOffset_LikeTheWriteCalls()
    {
        var handler = new StubHandler()
            .Get("JournalEntries", Array.Empty<object>())
            .Get("JournalEntries/3/todos", Array.Empty<object>());
        var api = Fixtures.Client(handler);

        await api.GetJournalEntriesAsync(-300, CancellationToken.None);
        await api.GetJournalTodosAsync(3, -300, CancellationToken.None);

        handler.Sent(HttpMethod.Get, "JournalEntries").Single().Query.Should().Be("?timezoneOffsetMinutes=-300");
        handler.Sent(HttpMethod.Get, "JournalEntries/3/todos").Single().Query.Should().Be("?timezoneOffsetMinutes=-300");
    }
}

public class ApiClientErrorTests
{
    [Fact]
    public async Task CodeAndMessage_AreExtracted_FromUnprocessableEntity()
    {
        var handler = new StubHandler().Post("TaskItems", new { code = "TASK_PARENT_NOT_FOUND", message = "The selected parent task was not found." }, HttpStatusCode.UnprocessableEntity);
        var api = Fixtures.Client(handler);

        var act = () => api.CreateTaskAsync(new CreateTaskRequest("t", null, "todo", "low", null, null, 9, null, 0), CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<TaskFlowApiException>()).Which;
        ex.Status.Should().Be(HttpStatusCode.UnprocessableEntity);
        ex.Code.Should().Be("TASK_PARENT_NOT_FOUND");
        ex.Message.Should().Be("The selected parent task was not found. [TASK_PARENT_NOT_FOUND]");
    }

    [Fact]
    public async Task ValidationArray_IsFlattened()
    {
        var body = """[{"propertyName":"Title","errorMessage":"Title is required."},{"propertyName":"Status","errorMessage":"Invalid status."}]""";
        var handler = new StubHandler().Post("TaskItems", body, HttpStatusCode.BadRequest);

        var act = () => Fixtures.Client(handler).CreateTaskAsync(new CreateTaskRequest("", null, "todo", "low", null, null, null, null, 0), CancellationToken.None);

        (await act.Should().ThrowAsync<TaskFlowApiException>())
            .Which.Message.Should().Be("Validation failed - Title: Title is required.; Status: Invalid status.");
    }

    [Fact]
    public async Task ProblemDetailsErrors_AreFlattened()
    {
        var body = """{"title":"One or more validation errors occurred.","errors":{"createDto":["The createDto field is required."]}}""";
        var handler = new StubHandler().Post("TaskItems", body, HttpStatusCode.BadRequest);

        var act = () => Fixtures.Client(handler).CreateTaskAsync(new CreateTaskRequest("", null, "todo", "low", null, null, null, null, 0), CancellationToken.None);

        (await act.Should().ThrowAsync<TaskFlowApiException>())
            .Which.Message.Should().Be("Validation failed - createDto: The createDto field is required.");
    }

    [Fact]
    public async Task ProblemDetailsErrorsMap_KeepsRootCode()
    {
        var body = """{"title":"Validation","errors":{"blockedReason":["Too long."]},"code":"TASK_BLOCKED_REASON_REQUIRES_BLOCKED_STATUS"}""";
        var handler = new StubHandler().Post("TaskItems", body, HttpStatusCode.UnprocessableEntity);

        var act = () => Fixtures.Client(handler).CreateTaskAsync(new CreateTaskRequest("t", null, "todo", "low", null, null, null, null, 0), CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<TaskFlowApiException>()).Which;
        ex.Code.Should().Be("TASK_BLOCKED_REASON_REQUIRES_BLOCKED_STATUS");
        ex.Message.Should().Be("Validation failed - blockedReason: Too long. [TASK_BLOCKED_REASON_REQUIRES_BLOCKED_STATUS]");
    }

    [Fact]
    public void TaskItemDto_Deserializes_BlockedFields_WhenPresent()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            Fixtures.Task(1, status: "Blocked", blockedReason: "Waiting on vendor", blockedAt: "2026-10-05T10:00:00Z", previousStatus: "Todo"),
            TaskFlowApiClient.Json);

        var task = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(json, TaskFlowApiClient.Json)!;

        task.IsBlocked.Should().BeTrue();
        task.BlockedReason.Should().Be("Waiting on vendor");
        task.BlockedAt.Should().Be(new DateTime(2026, 10, 5, 10, 0, 0, DateTimeKind.Utc));
        task.BlockedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
        task.PreviousStatus.Should().Be("Todo");
    }

    [Fact]
    public void TaskItemDto_Deserializes_BlockedFieldsAsNull_WhenAbsent()
    {
        var task = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(
            """{"id":1,"title":"t","status":"Todo","priority":"Low","childTaskCount":0,"moveCount":0,"daysTagged":0}""",
            TaskFlowApiClient.Json)!;

        task.BlockedReason.Should().BeNull();
        task.BlockedAt.Should().BeNull();
        task.PreviousStatus.Should().BeNull();
        task.IsBlocked.Should().BeFalse();
    }

    [Theory]
    [InlineData("Completed", true)]
    [InlineData("COMPLETED", true)]
    [InlineData("Todo", false)]
    [InlineData("InProgress", false)]
    [InlineData("Blocked", false)]
    public void TaskItemDto_IsDone_IsTrueOnlyForCompletedStatus(string status, bool expected)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Fixtures.Task(1, status: status), TaskFlowApiClient.Json);

        var task = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(json, TaskFlowApiClient.Json)!;

        task.IsDone.Should().Be(expected);
    }

    [Theory]
    [InlineData("true", "Todo", false)]
    [InlineData("false", "Completed", true)]
    public void TaskItemDto_Deserializes_IgnoringALeftoverIsCompleteField(string isComplete, string status, bool expectedDone)
    {
        var json = $$"""{"id":1,"title":"t","isComplete":{{isComplete}},"status":"{{status}}","priority":"Low","childTaskCount":0,"moveCount":0,"daysTagged":0}""";

        var task = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(json, TaskFlowApiClient.Json)!;

        task.Status.Should().Be(status);
        task.IsDone.Should().Be(expectedDone);
    }

    [Fact]
    public void TaskItemDto_Deserializes_StartedAt_WhenPresent()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            Fixtures.Task(1, status: "InProgress", startedAt: "2026-10-06T08:30:00Z"),
            TaskFlowApiClient.Json);

        var task = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(json, TaskFlowApiClient.Json)!;

        task.StartedAt.Should().Be(new DateTime(2026, 10, 6, 8, 30, 0, DateTimeKind.Utc));
        task.StartedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void TaskItemDto_Deserializes_StartedAtAsNull_WhenAbsent()
    {
        var task = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(
            """{"id":1,"title":"t","status":"Todo","priority":"Low","childTaskCount":0,"moveCount":0,"daysTagged":0}""",
            TaskFlowApiClient.Json)!;

        task.StartedAt.Should().BeNull();
        FluentActions.Invoking(() => Formatting.Task(task, Fixtures.Today, detailed: true)).Should().NotThrow();
    }

    [Fact]
    public void TaskItemDto_Deserializes_DateOnlyDueDate()
    {
        var task = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(
            """{"id":1,"title":"t","dueDate":"2026-10-12","status":"Todo","priority":"Low","childTaskCount":0,"moveCount":0,"daysTagged":0}""",
            TaskFlowApiClient.Json)!;

        task.DueDate.Should().Be(new DateOnly(2026, 10, 12));
    }

    [Fact]
    public void TaskItemDto_Deserializes_NullDueDateAsNull()
    {
        var task = System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(
            """{"id":1,"title":"t","dueDate":null,"status":"Todo","priority":"Low","childTaskCount":0,"moveCount":0,"daysTagged":0}""",
            TaskFlowApiClient.Json)!;

        task.DueDate.Should().BeNull();
    }

    [Fact]
    public void TaskItemDto_DateTimeDueDate_ThrowsJsonException()
    {
        Action act = () => System.Text.Json.JsonSerializer.Deserialize<TaskItemDto>(
            """{"id":1,"title":"t","dueDate":"2026-10-12T00:00:00Z","status":"Todo","priority":"Low","childTaskCount":0,"moveCount":0,"daysTagged":0}""",
            TaskFlowApiClient.Json);

        act.Should().Throw<System.Text.Json.JsonException>();
    }

    [Fact]
    public void ProjectDto_Deserializes_BlockedCount_DefaultingToZero()
    {
        var with = System.Text.Json.JsonSerializer.Deserialize<ProjectDto>(
            System.Text.Json.JsonSerializer.Serialize(Fixtures.Project(1, "A", open: 5, blockedCount: 2), TaskFlowApiClient.Json), TaskFlowApiClient.Json)!;
        var without = System.Text.Json.JsonSerializer.Deserialize<ProjectDto>(
            """{"id":1,"name":"A","isArchived":false,"createdAt":"2026-10-01T00:00:00Z","openTaskCount":1,"completedTaskCount":0}""", TaskFlowApiClient.Json)!;

        with.BlockedCount.Should().Be(2);
        without.BlockedCount.Should().Be(0);
    }

    [Fact]
    public async Task NotFound_HasFriendlyMessage_EvenWithProblemDetailsBody()
    {
        var api = Fixtures.Client(new StubHandler().On(HttpMethod.Get, "TaskItems/9", """{"title":"Not Found","status":404}""", HttpStatusCode.NotFound));

        var act = () => api.GetTaskAsync(9, CancellationToken.None);

        (await act.Should().ThrowAsync<TaskFlowApiException>())
            .Which.Message.Should().Be("Not found (GET TaskItems/9): the item does not exist.");
    }

    [Fact]
    public async Task ServerErrors_DoNotLeakBodies()
    {
        var handler = new StubHandler().Put("JournalEntries/1", "System.Exception: secret stack trace", HttpStatusCode.InternalServerError);

        var act = () => Fixtures.Client(handler).UpdateJournalEntryAsync(1, "t", "s", CancellationToken.None);

        var message = (await act.Should().ThrowAsync<TaskFlowApiException>()).Which.Message;
        message.Should().Contain("500").And.Contain("PUT JournalEntries/1").And.NotContain("secret");
    }

    [Fact]
    public async Task UnparseableErrorBody_FallsBackToStatusLine()
    {
        var act = () => Fixtures.Client(new StubHandler().On(HttpMethod.Get, "Projects", "<html>bad</html>", HttpStatusCode.ServiceUnavailable)).GetProjectsAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<TaskFlowApiException>()).Which.Message.Should().Contain("503");
    }
}

public class ServiceRegistrationTests
{
    [Theory]
    [InlineData(null, "http://localhost:8081")]
    [InlineData("", "http://localhost:8081")]
    [InlineData("  ", "http://localhost:8081")]
    [InlineData("http://example.test:9000/", "http://example.test:9000")]
    [InlineData("${user_config.api_url}", "http://localhost:8081")]
    [InlineData("ftp://example.test", "http://localhost:8081")]
    [InlineData("localhost:8081", "http://localhost:8081")]
    public void BaseUrl_UsesDefaultOrTrimmedValue(string? configured, string expected)
    {
        using var provider = new ServiceCollection().AddTaskFlowApi(configured).BuildServiceProvider();

        provider.GetRequiredService<TaskFlowApiClient>().BaseUrl.Should().Be(expected);
    }
}

public class InputParsingTests
{
    private static readonly DateOnly Today = new(2026, 10, 9);

    [Theory]
    [InlineData("2026-12-31", "2026-12-31")]
    [InlineData("today", "2026-10-09")]
    [InlineData("Tomorrow", "2026-10-10")]
    [InlineData(" yesterday ", "2026-10-08")]
    public void ParseDate_AcceptsIsoAndKeywords(string input, string expected) =>
        InputParsing.ParseDate(input, Today, "d").Should().Be(DateOnly.Parse(expected));

    [Theory]
    [InlineData("12/31/2026")]
    [InlineData("next friday")]
    public void ParseDate_RejectsOtherFormats_WithAHint(string input) =>
        FluentActions.Invoking(() => InputParsing.ParseDate(input, Today, "dueDate"))
            .Should().Throw<McpException>().WithMessage("*dueDate*yyyy-MM-dd*");

    [Theory]
    [InlineData("2026-10-09", "2026-10-09")]
    [InlineData(" 2026-10-09 ", "2026-10-09")]
    [InlineData("2026-09-01", "2026-09-01")]
    [InlineData("Today", "2026-10-09")]
    [InlineData("today", "2026-10-09")]
    [InlineData("TOMORROW", "2026-10-10")]
    [InlineData("tomorrow", "2026-10-10")]
    public void ParsePlanDay_AcceptsTodayTomorrowAndIso(string input, string expected) =>
        InputParsing.ParsePlanDay(input, Today, "journalDate").Should().Be(DateOnly.Parse(expected));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ParsePlanDay_NullOrBlank_IsAbsent(string? input) =>
        InputParsing.ParsePlanDay(input, Today, "journalDate").Should().BeNull();

    [Theory]
    [InlineData("yesterday")]
    [InlineData("none")]
    [InlineData("2026-1-5")]
    [InlineData("26-10-09")]
    [InlineData("2026/10/09")]
    [InlineData("20261009")]
    [InlineData("2026-10-09T00:00:00")]
    [InlineData("2026-02-30")]
    public void ParsePlanDay_RejectsEverythingElse_WithTheAcceptedForms(string input) =>
        FluentActions.Invoking(() => InputParsing.ParsePlanDay(input, Today, "journalDate"))
            .Should().Throw<McpException>()
            .WithMessage($"journalDate '{input}' is not valid. Use today, tomorrow, or yyyy-MM-dd (today or later), e.g. 2026-10-10.*set_journal_todos*");

    [Fact]
    public void ParseDateOrToday_DefaultsToToday() =>
        InputParsing.ParseDateOrToday(null, Today, "d").Should().Be(Today);

    [Fact]
    public void Normalize_RejectsUnknownValues_ListingAllowed()
    {
        FluentActions.Invoking(() => InputParsing.NormalizePriority("urgent")).Should().Throw<McpException>().WithMessage("*low, medium, high*");
        FluentActions.Invoking(() => InputParsing.NormalizeStatus("done")).Should().Throw<McpException>().WithMessage("*Allowed values: draft, todo, inprogress, blocked, completed.");
        InputParsing.NormalizePriority(" HIGH ").Should().Be("high");
    }

    [Fact]
    public void NormalizeStatus_AcceptsBlocked_CaseInsensitively() =>
        InputParsing.NormalizeStatus(" BLOCKED ").Should().Be("blocked");

    [Theory]
    [InlineData("inprogress")]
    [InlineData("InProgress")]
    [InlineData(" INPROGRESS ")]
    public void NormalizeStatus_AcceptsInProgress_AnyCasing(string input) =>
        InputParsing.NormalizeStatus(input).Should().Be("inprogress");

    [Fact]
    public void TimeHelpers_UseTheLocalTimeZone()
    {
        var time = Fixtures.Time();

        InputParsing.Today(time).Should().Be(Today);
        InputParsing.LocalNow(time).OffsetMinutes.Should().Be(-420);
    }

    [Fact]
    public void CountingTimeProvider_OneGetLocalNow_IsOneUtcRead()
    {
        var provider = new CountingTimeProvider();

        provider.GetLocalNow();

        provider.UtcReads.Should().Be(1);
    }

    [Fact]
    public void LocalNow_ReturnsDateAndOffset_FromOneRead()
    {
        var time = Fixtures.Time(new DateTimeOffset(2026, 10, 10, 2, 0, 0, TimeSpan.Zero), -300);

        var (today, offset) = InputParsing.LocalNow(time);

        today.Should().Be(Today);
        offset.Should().Be(-300);
    }

    [Fact]
    public void Today_IsTheLocalDate_NotTheUtcDate()
    {
        var time = Fixtures.Time();
        time.SetUtcNow(new DateTimeOffset(2026, 10, 10, 3, 0, 0, TimeSpan.Zero)); // still Oct 9 at UTC-7

        InputParsing.Today(time).Should().Be(Today);
    }
}

public class JournalDateSerializationTests
{
    [Fact]
    public void UpdateTaskRequest_SerializesJournalDate_LikeCreateTaskRequest()
    {
        var day = new DateOnly(2026, 10, 10);
        var create = new CreateTaskRequest("t", null, "todo", "low", null, day, null, null, 0);
        var update = new UpdateTaskRequest("t", null, "todo", "low", null, null, false, 0, JournalDate: day);

        var created = System.Text.Json.JsonSerializer.SerializeToElement(create, TaskFlowApiClient.Json);
        var updated = System.Text.Json.JsonSerializer.SerializeToElement(update, TaskFlowApiClient.Json);

        updated.GetProperty("journalDate").GetString().Should().Be("2026-10-10").And.Be(created.GetProperty("journalDate").GetString());
    }

    [Fact]
    public void UpdateTaskRequest_WithoutJournalDate_SendsAnExplicitNull()
    {
        var update = new UpdateTaskRequest("t", null, "todo", "low", null, null, false, 0);

        var json = System.Text.Json.JsonSerializer.SerializeToElement(update, TaskFlowApiClient.Json);

        json.TryGetProperty("journalDate", out var property).Should().BeTrue();
        property.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }
}

public class TaskPatchTests
{
    [Fact]
    public async Task PatchTaskAsync_SendsOnlyThePropertiesSet_AnAbsentOneIsNotNull()
    {
        var handler = new StubHandler().Patch("TaskItems/5", Fixtures.Task(5));
        var api = Fixtures.Client(handler);

        await api.PatchTaskAsync(5, new TaskPatch().Set("priority", "low").Set("timezoneOffsetMinutes", -420), CancellationToken.None);

        handler.Sent(HttpMethod.Patch, "TaskItems/5").Single().Body.Should().Be("""{"priority":"low","timezoneOffsetMinutes":-420}""");
    }

    [Fact]
    public async Task PatchTaskAsync_SendsAnExplicitNull_OnlyForAClear()
    {
        var handler = new StubHandler().Patch("TaskItems/5", Fixtures.Task(5));
        var api = Fixtures.Client(handler);
        string? none = null;
        DateOnly? noDay = null;

        await api.PatchTaskAsync(
            5,
            new TaskPatch().Set("description", none).Set("dueDate", noDay).Clear("projectId").Clear("goalId").Set("dueDate", new DateOnly(2026, 10, 12)),
            CancellationToken.None);

        var body = handler.BodyOf(HttpMethod.Patch, "TaskItems/5");
        body.GetProperty("description").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        body.GetProperty("projectId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        body.GetProperty("goalId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        body.GetProperty("dueDate").GetString().Should().Be("2026-10-12");
        body.EnumerateObject().Should().HaveCount(4);
    }

    [Fact]
    public void AnEmptyPatch_HasNoChanges()
    {
        new TaskPatch().HasChanges.Should().BeFalse();
        new TaskPatch().Clear("goalId").HasChanges.Should().BeTrue();
    }

    [Fact]
    public async Task AppendJournalSummaryAsync_PostsTheTextToTheAppendRoute()
    {
        var handler = new StubHandler().Post("JournalEntries/3/summary/append", Fixtures.Journal(3, "2026-10-09", "ab"));
        var api = Fixtures.Client(handler);

        var entry = await api.AppendJournalSummaryAsync(3, "b", CancellationToken.None);

        handler.BodyOf(HttpMethod.Post, "JournalEntries/3/summary/append").GetProperty("text").GetString().Should().Be("b");
        entry.Summary.Should().Be("ab");
    }
}

public class ToolGuardWriteTests
{
    private static TaskFlowApiClient Api() => Fixtures.Client(new StubHandler());

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task A4xxRefusal_SaysNothingWasSaved(HttpStatusCode status)
    {
        var act = () => ToolGuard.WriteAsync<int>(Api(), CancellationToken.None, () => throw new TaskFlowApiException(status, null, "Refused."), "hint");

        var ex = (await act.Should().ThrowAsync<McpException>()).Which;
        ex.Message.Should().Be("Refused. Nothing was saved.");
        ex.InnerException.Should().BeOfType<TaskFlowApiException>();
    }

    [Fact]
    public async Task ARefusalWithGuidance_PutsTheSentenceOnItsOwnLine()
    {
        var details = System.Text.Json.JsonDocument.Parse("""{"nowGoalId":1,"nowGoalTitle":"Ship"}""").RootElement.Clone();
        var act = () => ToolGuard.WriteAsync<int>(
            Api(), CancellationToken.None, () => throw new TaskFlowApiException(HttpStatusCode.UnprocessableEntity, ErrorCodes.TaskGoalNotNow, "Not now.", details), "hint");

        var message = (await act.Should().ThrowAsync<McpException>()).Which.Message;
        message.Split('\n').Last().Should().Be("Nothing was saved.");
        message.Should().Contain("Now goal: #1 Ship");
    }

    [Fact]
    public async Task A5xx_IsNotARefusal_AndPassesThroughUnchanged()
    {
        var act = () => ToolGuard.WriteAsync<int>(Api(), CancellationToken.None, () => throw new TaskFlowApiException(HttpStatusCode.InternalServerError, null, "Server error."), "hint");

        (await act.Should().ThrowAsync<TaskFlowApiException>()).Which.Message.Should().Be("Server error.");
    }

    [Fact]
    public async Task ATimeout_IsAnUnreachableSignal_ThatCarriesTheCallSitesHint()
    {
        var act = () => ToolGuard.WriteAsync<int>(Api(), CancellationToken.None, () => throw new TaskCanceledException(), "Call-site hint.");

        var ex = (await act.Should().ThrowAsync<ApiUnreachableException>()).Which;
        ex.Message.Should().Contain("did not respond in time").And.EndWith("Call-site hint.").And.NotContain("get_task").And.NotContain("Nothing was saved");
    }

    [Fact]
    public async Task ACancellationByTheCaller_IsNotATimeout()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => ToolGuard.WriteAsync<int>(Api(), cts.Token, () => throw new TaskCanceledException(), "hint");

        await act.Should().ThrowAsync<TaskCanceledException>();
    }

    [Fact]
    public async Task AnUnreachableApi_IsNotARefusal()
    {
        var act = () => ToolGuard.WriteAsync<int>(Api(), CancellationToken.None, () => throw new HttpRequestException("refused"), "hint");

        await act.Should().ThrowAsync<HttpRequestException>();
    }
}

public class ProjectResolverTests
{
    private static readonly IReadOnlyList<ProjectDto> Projects =
    [
        new(1, "Alpha Launch", null, false, DateTime.UtcNow, null, 0, 0),
        new(2, "Beta", null, false, DateTime.UtcNow, null, 0, 0),
        new(3, "Alpha Support", null, false, DateTime.UtcNow, null, 0, 0),
    ];

    [Theory]
    [InlineData("2", 2)]
    [InlineData("beta", 2)]
    [InlineData("BETA", 2)]
    [InlineData("launch", 1)]
    [InlineData("alpha launch", 1)]
    public void Resolves_ById_ExactName_OrUniquePartial(string input, int expectedId) =>
        ProjectResolver.Resolve(Projects, input).Id.Should().Be(expectedId);

    [Fact]
    public void Ambiguous_PartialMatch_Throws_ListingMatches() =>
        FluentActions.Invoking(() => ProjectResolver.Resolve(Projects, "alpha"))
            .Should().Throw<McpException>().WithMessage("*ambiguous*Alpha Launch*Alpha Support*");

    [Fact]
    public void Unknown_Throws_ListingAvailableProjects() =>
        FluentActions.Invoking(() => ProjectResolver.Resolve(Projects, "nope"))
            .Should().Throw<McpException>().WithMessage("*No project matches 'nope'*'Beta' (#2)*");

    [Fact]
    public void NoProjects_Throws_SuggestingCreation() =>
        FluentActions.Invoking(() => ProjectResolver.Resolve([], "x"))
            .Should().Throw<McpException>().WithMessage("*save_project*");
}

public class ToolGuardTests
{
    [Fact]
    public async Task ApiErrors_BecomeMcpExceptions_WithTheApiMessage()
    {
        var api = Fixtures.Client(new StubHandler());

        var act = () => ToolGuard.RunAsync(api, CancellationToken.None, () => throw new TaskFlowApiException(HttpStatusCode.Conflict, null, "already exists"));

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Be("already exists");
    }

    [Theory]
    [InlineData(ErrorCodes.BlockDraftNotAllowed, "Make the task Todo first (status=todo), then block it.")]
    [InlineData(ErrorCodes.BlockCompletedNotAllowed, "Reopen the task first (complete=false), then block it.")]
    [InlineData(ErrorCodes.BlockedReasonRequiresBlockedStatus, "omit blockedReason")]
    [InlineData(ErrorCodes.StartNotAllowed, "set status=todo first")]
    [InlineData(ErrorCodes.StartNotAllowed, "reopen it first (complete=false)")]
    [InlineData(ErrorCodes.CreationPastDayNotAllowed, "or omit journalDate")]
    [InlineData(ErrorCodes.CreationPastDayNotAllowed, "journalDate must be today or later")]
    [InlineData(ErrorCodes.PlanHasOpenSubtasks, "Plan its subtasks instead")]
    [InlineData(ErrorCodes.ParentCompletedNotAllowed, "Reopen the parent first")]
    [InlineData(ErrorCodes.ParentStatusDerived, "Change the status of its subtasks")]
    [InlineData(ErrorCodes.PlanCompletedNotAllowed, "Omit journalDate")]
    public async Task UnprocessableBlockCodes_GetOneLineOfGuidance(string code, string expectedGuidance)
    {
        var api = Fixtures.Client(new StubHandler());

        var act = () => ToolGuard.RunAsync(api, CancellationToken.None, () => throw new TaskFlowApiException(HttpStatusCode.UnprocessableEntity, code, $"Nope. [{code}]"));

        var message = (await act.Should().ThrowAsync<McpException>()).Which.Message;
        message.Should().StartWith($"Nope. [{code}]\n").And.Contain(expectedGuidance);
        message.Split('\n').Should().HaveCount(2);
    }

    [Theory]
    [InlineData(ErrorCodes.PlanHasOpenSubtasks, "update_task")]
    [InlineData(ErrorCodes.ParentCompletedNotAllowed, "update_task")]
    [InlineData(ErrorCodes.ParentStatusDerived, "update_tasks")]
    [InlineData(ErrorCodes.PlanCompletedNotAllowed, "journalDate")]
    public void WithGuidance_ForTheNewCodes_NamesAToolOrParameter_AndNoSubtaskId(string code, string expectedName)
    {
        var ex = new TaskFlowApiException(HttpStatusCode.UnprocessableEntity, code, $"Nope. [{code}]");

        var guidance = ToolGuard.WithGuidance(ex).Split('\n')[1];

        guidance.Should().Contain(expectedName).And.NotContain("#").And.NotMatchRegex(@"\d+");
    }

    [Fact]
    public void WithGuidance_ForACodelessUnprocessableError_ReturnsTheRawMessage()
    {
        var ex = new TaskFlowApiException(HttpStatusCode.UnprocessableEntity, null, "Plain failure");

        ToolGuard.WithGuidance(ex).Should().Be("Plain failure");
    }

    [Fact]
    public async Task UnknownUnprocessableCode_GetsNoGuidance()
    {
        var api = Fixtures.Client(new StubHandler());

        var act = () => ToolGuard.RunAsync(api, CancellationToken.None, () => throw new TaskFlowApiException(HttpStatusCode.UnprocessableEntity, "OTHER", "Nope. [OTHER]"));

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Be("Nope. [OTHER]");
    }

    [Fact]
    public async Task ConnectionFailures_ExplainHowToStartTheApi()
    {
        var api = Fixtures.Client(new StubHandler());

        var act = () => ToolGuard.RunAsync(api, CancellationToken.None, () => throw new HttpRequestException("refused"));

        (await act.Should().ThrowAsync<McpException>()).Which.Message
            .Should().Contain("http://localhost:8081").And.Contain("docker compose up -d").And.Contain("TASKFLOW_API_URL");
    }

    [Fact]
    public async Task Timeouts_AreReported()
    {
        var api = Fixtures.Client(new StubHandler());

        var act = () => ToolGuard.RunAsync(api, CancellationToken.None, () => throw new TaskCanceledException());

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Contain("did not respond in time");
    }

    [Fact]
    public async Task CallerCancellation_IsNotSwallowed()
    {
        var api = Fixtures.Client(new StubHandler());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => ToolGuard.RunAsync(api, cts.Token, () => throw new TaskCanceledException());

        await act.Should().ThrowAsync<TaskCanceledException>();
    }

    [Fact]
    public async Task McpExceptions_PassThroughUnchanged()
    {
        var api = Fixtures.Client(new StubHandler());
        var original = new McpException("bad input");

        var act = () => ToolGuard.RunAsync(api, CancellationToken.None, () => throw original);

        (await act.Should().ThrowAsync<McpException>()).Which.Should().BeSameAs(original);
    }
}

/// <summary>Guards the tool surface against drift: names, descriptions and parameter docs are what the model sees.</summary>
public class ToolSurfaceTests
{
    private static readonly string[] ExpectedTools =
    [
        "list_projects", "save_project", "project_status",
        "list_tasks", "get_task", "create_tasks", "update_task", "update_tasks", "delete_task", "add_task_note",
        "get_journal", "set_journal_todos", "add_log_entry", "update_journal",
        "weekly_review",
        "list_areas", "save_area", "delete_area",
        "list_goals", "save_goal", "swap_now", "delete_goal",
    ];

    private static IEnumerable<(MethodInfo Method, McpServerToolAttribute Attribute)> Tools() =>
        typeof(TaskTools).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .SelectMany(t => t.GetMethods())
            .Select(m => (Method: m, Attribute: m.GetCustomAttribute<McpServerToolAttribute>()!))
            .Where(x => x.Attribute is not null);

    [Fact]
    public void ExposesExactlyTheExpectedTools() =>
        Tools().Select(t => t.Attribute.Name).Should().BeEquivalentTo(ExpectedTools);

    [Fact]
    public void EveryTool_HasADescription() =>
        Tools().Where(t => t.Method.GetCustomAttribute<DescriptionAttribute>() is not { Description.Length: > 40 })
            .Select(t => t.Attribute.Name).Should().BeEmpty("a tool description should explain when and how to use it");

    [Fact]
    public void EveryParameter_IsDocumented() =>
        Tools().SelectMany(t => t.Method.GetParameters()
                .Where(p => p.ParameterType != typeof(CancellationToken) && p.GetCustomAttribute<DescriptionAttribute>() is null)
                .Select(p => $"{t.Attribute.Name}.{p.Name}"))
            .Should().BeEmpty();

    [Fact]
    public void UpdateTask_DocumentsBlockedReason_AndBlockedStatus()
    {
        var update = Tools().Single(t => t.Attribute.Name == "update_task").Method;

        update.GetParameters().Should().Contain(p => p.Name == "blockedReason" && p.GetCustomAttribute<DescriptionAttribute>() != null);
        update.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().Contain("Blocked");
        Tools().Single(t => t.Attribute.Name == "list_tasks").Method.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().Contain("Blocked");
    }

    [Fact]
    public void UpdateTask_DocumentsJournalDate_AsAnOptionalParameterBeforeTheCancellationToken()
    {
        var update = Tools().Single(t => t.Attribute.Name == "update_task").Method;
        var parameters = update.GetParameters().Select(p => p.Name).ToList();

        var journalDate = update.GetParameters().SingleOrDefault(p => p.Name == "journalDate");
        journalDate.Should().NotBeNull("update_task must expose journalDate");
        journalDate!.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().NotBeNullOrWhiteSpace().And.Contain("dueDate");
        journalDate.HasDefaultValue.Should().BeTrue();
        parameters.IndexOf("journalDate").Should().Be(parameters.IndexOf("blockedReason") + 1);
        parameters.IndexOf("journalDate").Should().Be(parameters.IndexOf("ct") - 1);

        var property = typeof(TaskUpdate).GetProperty("JournalDate");
        property.Should().NotBeNull("TaskUpdate must expose JournalDate");
        property!.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void UpdateTools_DescribeJournalDate_AndKeepItOptionalInTheSchema()
    {
        var updateTask = Tools().Single(t => t.Attribute.Name == "update_task").Method;
        var updateTasks = Tools().Single(t => t.Attribute.Name == "update_tasks").Method;

        updateTask.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().Contain("journalDate").And.Contain("dueDate");
        updateTasks.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().Contain("journalDate");
        foreach (var method in new[] { updateTask, updateTasks })
        {
            method.GetCustomAttribute<DescriptionAttribute>()!.Description
                .Should().Contain("open subtasks").And.Contain("Blocked counts as open").And.Contain("follows its subtasks").And.Contain("completed task cannot be planned");
        }

        var singleSchema = McpServerTool.Create(updateTask, new TaskTools(Fixtures.Client(new StubHandler()), Fixtures.Time())).ProtocolTool.InputSchema;
        singleSchema.GetProperty("properties").TryGetProperty("journalDate", out _).Should().BeTrue();
        RequiredNames(singleSchema).Should().NotContain("journalDate").And.Contain("id");

        var batchSchema = McpServerTool.Create(updateTasks, new TaskTools(Fixtures.Client(new StubHandler()), Fixtures.Time())).ProtocolTool.InputSchema;
        var item = batchSchema.GetProperty("properties").GetProperty("tasks").GetProperty("items");
        item.GetProperty("properties").TryGetProperty("journalDate", out _).Should().BeTrue();
        RequiredNames(item).Should().NotContain("journalDate");
    }

    [Fact]
    public void JournalAndCreateTools_DescribeTheSubtaskPlanningRules()
    {
        string Description(string name) => Tools().Single(t => t.Attribute.Name == name).Method.GetCustomAttribute<DescriptionAttribute>()!.Description;

        Description("get_journal").Should().Contain("Context").And.Contain("not counted").And.NotContain("completed subtasks are hidden");
        Description("set_journal_todos").Should().Contain("open subtasks cannot be planned").And.Contain("completed task cannot be planned")
            .And.NotContain("also removes its subtasks");
        Description("create_tasks").Should().Contain("Completed parent").And.NotContain("open subtasks");
        typeof(TaskUpdate).GetProperty("JournalDate")!.GetCustomAttribute<DescriptionAttribute>()!.Description
            .Should().Contain("open subtasks cannot be planned").And.NotContain("does not plan its subtasks");
    }

    [Fact]
    public void UpdateTools_DescribeOneRequest_TheGoalReset_AndNoPartialSaves()
    {
        var updateTask = Tools().Single(t => t.Attribute.Name == "update_task");
        var updateTasks = Tools().Single(t => t.Attribute.Name == "update_tasks");

        // A same-value PATCH is a no-op, so the idempotent hint stays true.
        updateTask.Attribute.Idempotent.Should().BeTrue();
        updateTasks.Attribute.Idempotent.Should().BeTrue();
        Tools().Single(t => t.Attribute.Name == "update_journal").Attribute.Idempotent.Should().BeFalse();

        var single = updateTask.Method.GetCustomAttribute<DescriptionAttribute>()!.Description;
        single.Should().Contain("saved together with the other fields in one request").And.Contain("a refusal changes nothing")
            .And.Contain("resets its goal (inherited from the parent, else none)").And.Contain("a task in no project cannot have a goal")
            .And.NotContain("fields were saved").And.NotContain("retry only");

        var batch = updateTasks.Method.GetCustomAttribute<DescriptionAttribute>()!.Description;
        batch.Should().Contain("each is all-or-nothing").And.Contain("that item changed nothing").And.Contain("Only the 'x' items need a retry")
            .And.Contain("'not attempted'").And.Contain("resets its goal")
            .And.NotContain("Retry only the 'x' items").And.NotContain("something was saved");

        updateTask.Method.GetParameters().Single(p => p.Name == "project").GetCustomAttribute<DescriptionAttribute>()!.Description
            .Should().Contain("rejects the whole update before anything is saved");
        typeof(TaskUpdate).GetProperty("Project")!.GetCustomAttribute<DescriptionAttribute>()!.Description
            .Should().Contain("rejects the whole update before anything is saved");
    }

    [Fact]
    public void CreateTasks_And_SaveGoal_DescribeTheirSingleRequests()
    {
        var create = Tools().Single(t => t.Attribute.Name == "create_tasks").Method.GetCustomAttribute<DescriptionAttribute>()!.Description;
        create.Should().Contain("in the same request: a refused task is not created").And.Contain("check with list_tasks or get_task before retrying")
            .And.NotContain("goal cannot be assigned");

        var position = Tools().Single(t => t.Attribute.Name == "save_goal").Method.GetParameters().Single(p => p.Name == "position")
            .GetCustomAttribute<DescriptionAttribute>()!.Description;
        position.Should().Contain("the API refuses an out-of-range position or a non-Next result").And.Contain("a refusal changes nothing");
    }

    /// <summary>Older Claude Code versions cut a longer description, dropping the rules at its end.</summary>
    [Fact]
    public void EveryToolDescription_FitsClaudeCodesLimit() =>
        Tools().Where(t => t.Method.GetCustomAttribute<DescriptionAttribute>()!.Description.Length >= 2048)
            .Select(t => t.Attribute.Name).Should().BeEmpty();

    private static List<string> RequiredNames(System.Text.Json.JsonElement schema) =>
        schema.TryGetProperty("required", out var required)
            ? required.EnumerateArray().Select(e => e.GetString()!).ToList()
            : [];

    [Fact]
    public void UpdateTasks_DocumentsEveryItemProperty_AndLimits()
    {
        var update = Tools().Single(t => t.Attribute.Name == "update_tasks");

        typeof(TaskUpdate).GetProperties().Where(p => p.GetCustomAttribute<DescriptionAttribute>() is null).Select(p => p.Name).Should().BeEmpty();
        update.Attribute.Idempotent.Should().BeTrue();
        update.Method.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().Contain("25").And.Contain("update_task");
    }

    [Fact]
    public void UpdateJournal_DocumentsAppend_AndIsNotIdempotent()
    {
        var update = Tools().Single(t => t.Attribute.Name == "update_journal");

        update.Method.GetParameters().Should().Contain(p => p.Name == "append" && p.GetCustomAttribute<DescriptionAttribute>() != null);
        update.Method.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().Contain("append=true").And.Contain("not idempotent");
        update.Attribute.Idempotent.Should().BeFalse();
    }

    [Fact]
    public void ListTasks_DescriptionsMentionNewFiltersAndAllNineViews()
    {
        var method = Tools().Single(t => t.Attribute.Name == "list_tasks").Method;
        var toolDescription = method.GetCustomAttribute<DescriptionAttribute>()!.Description;
        var viewDescription = method.GetParameters().Single(p => p.Name == "view").GetCustomAttribute<DescriptionAttribute>()!.Description;
        string[] views = ["open", "all", "completed", "overdue", "due_soon", "stale", "unassigned", "today", "blocked"];

        toolDescription.Should().Contain("completedFrom").And.Contain("completedTo").And.Contain("plannedDate");
        views.Should().OnlyContain(v => toolDescription.Contains(v) && viewDescription.Contains(v));
        foreach (var name in new[] { "completedFrom", "completedTo", "plannedDate" })
        {
            var description = method.GetParameters().Single(p => p.Name == name).GetCustomAttribute<DescriptionAttribute>()!.Description;
            description.Should().Contain("yyyy-MM-dd").And.Contain("yesterday");
        }
    }

    [Fact]
    public void ReadOnlyAndDestructiveFlags_AreSetWhereExpected()
    {
        var byName = Tools().ToDictionary(t => t.Attribute.Name!, t => t.Attribute);

        foreach (var name in new[] { "list_projects", "project_status", "list_tasks", "get_task", "weekly_review", "list_areas", "list_goals" })
        {
            byName[name].ReadOnly.Should().BeTrue(name);
        }

        byName["delete_goal"].Destructive.Should().BeTrue();
        byName["delete_goal"].Idempotent.Should().BeFalse();
        byName["swap_now"].Idempotent.Should().BeTrue();
        byName["save_goal"].Idempotent.Should().BeFalse("a repeated create makes a second goal");

        byName["delete_task"].Destructive.Should().BeTrue();
        byName["delete_area"].Destructive.Should().BeTrue();
        byName["delete_area"].Idempotent.Should().BeFalse();
        byName["save_area"].Idempotent.Should().BeTrue();
    }

    [Fact]
    public void GetJournal_NoLongerClaimsToBeSafe_AndSaysItCanStartTodayAndMoveTasks()
    {
        string Description(string name) => Tools().Single(t => t.Attribute.Name == name).Method.GetCustomAttribute<DescriptionAttribute>()!.Description;

        Description("get_journal").Should().NotContain("is safe").And.NotContain("Creates the day's journal entry if it does not exist yet")
            .And.Contain("moves unfinished tasks from earlier days").And.Contain("only reads and creates nothing").And.Contain("which tasks moved");
        foreach (var name in new[] { "add_log_entry", "update_journal", "set_journal_todos" })
        {
            Description(name).Should().Contain("moves unfinished tasks from earlier days", name);
        }

        Description("set_journal_todos").Should().Contain("refuses before any change").And.Contain("Removing tasks from a past day is still allowed")
            .And.NotContain("the API rejects planning onto a past day");
    }

    [Fact]
    public void GetJournal_Attributes_AreNotReadOnly_NotNonDestructive_AndNotIdempotent()
    {
        // Starting today moves existing tasks, so the defaults for Destructive and Idempotent are the honest values.
        var attribute = Tools().Single(t => t.Attribute.Name == "get_journal").Attribute;

        attribute.ReadOnly.Should().BeFalse();
        attribute.Destructive.Should().BeTrue("Destructive stays at its default; Destructive = false would claim additive-only updates");
        attribute.Idempotent.Should().BeFalse();
    }

    [Fact]
    public void OtherJournalTools_StayWithoutReadOnly()
    {
        var byName = Tools().ToDictionary(t => t.Attribute.Name!, t => t.Attribute);

        foreach (var name in new[] { "set_journal_todos", "add_log_entry", "update_journal" })
        {
            byName[name].ReadOnly.Should().BeFalse(name);
        }
    }

    [Fact]
    public void GetJournal_Description_LeadsWithTheSideEffect()
    {
        var description = Tools().Single(t => t.Attribute.Name == "get_journal").Method.GetCustomAttribute<DescriptionAttribute>()!.Description;

        var firstSentence = description[..description.IndexOf(". ", StringComparison.Ordinal)];
        firstSentence.Should().Contain("starts the day").And.Contain("moves unfinished tasks");
    }

    [Fact]
    public void SaveArea_RequiresOnlyTheName()
    {
        var method = Tools().Single(t => t.Attribute.Name == "save_area").Method;

        var schema = McpServerTool.Create(method, new AreaTools(Fixtures.Client(new StubHandler()))).ProtocolTool.InputSchema;

        RequiredNames(schema).Should().Equal("name");
    }
}
