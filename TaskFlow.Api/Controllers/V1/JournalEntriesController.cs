using Asp.Versioning;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.Api.DTOs;
using TaskFlow.Api.Helpers;
using TaskFlow.Api.Mappers;
using TaskFlow.Api.Models;
using TaskFlow.Api.Repositories;
using TaskFlow.Api.Services;
using TaskFlow.Api.Validators;

namespace TaskFlow.Api.Controllers.V1;

[ApiController]
[ApiVersion(ApiVersions.V1)]
[Route("api/v{version:apiVersion}/[controller]")]
public class JournalEntriesController(
    IJournalEntryRepository journalRepo,
    IValidator<JournalEntry> validator,
    IValidator<CreateJournalEntryDto> createValidator,
    IValidator<CarryForwardRequestDto> carryForwardValidator,
    IValidator<JournalDayQueryDto> queryValidator,
    IJournalDayService journalDayService) : ControllerBase
{
    private readonly IJournalDayService _journalDayService = journalDayService;
    private readonly IValidator<JournalDayQueryDto> _queryValidator = queryValidator;
    private readonly IValidator<CreateJournalEntryDto> _createValidator = createValidator;
    private readonly IValidator<CarryForwardRequestDto> _carryForwardValidator = carryForwardValidator;
    private const string GetRouteEntryName = "GetJournalEntryV1";
    private readonly IJournalEntryRepository _journalRepo = journalRepo;
    private readonly IValidator<JournalEntry> _validator = validator;

    // GET: api/v1/JournalEntries
    // TodoTaskItemIds are the tasks (roots and subtasks) that are todos on each entry's day (see JournalDayRule); the optional
    // timezoneOffsetMinutes turns completion instants into local days (UTC when omitted).
    [HttpGet]
    public async Task<ActionResult<IEnumerable<JournalEntryResponseDto>>> GetAll([FromQuery] JournalDayQueryDto query)
    {
        var queryValidation = await _queryValidator.ValidateAsync(query);
        if (!queryValidation.IsValid)
        {
            return BadRequest(queryValidation.Errors);
        }

        var entries = (await _journalRepo.GetAllAsync()).ToList();
        return Ok(await ToDtosAsync(entries, query.TimezoneOffsetMinutes));
    }

    // GET: api/v1/JournalEntries/5
    [HttpGet("{id}", Name = GetRouteEntryName)]
    public async Task<ActionResult<JournalEntryResponseDto>> Get(int id, [FromQuery] JournalDayQueryDto query)
    {
        var queryValidation = await _queryValidator.ValidateAsync(query);
        if (!queryValidation.IsValid)
        {
            return BadRequest(queryValidation.Errors);
        }

        var entry = await _journalRepo.GetByIdAsync(id);
        if (entry is null)
        {
            return NotFound();
        }

        return Ok(await ToDtoAsync(entry, query.TimezoneOffsetMinutes));
    }

    // POST: api/v1/JournalEntries
    [HttpPost]
    public async Task<ActionResult<JournalEntryResponseDto>> Create([FromBody] CreateJournalEntryDto dto)
    {
        var dtoValidation = await _createValidator.ValidateAsync(dto);
        if (!dtoValidation.IsValid)
        {
            return BadRequest(dtoValidation.Errors);
        }

        // Existence is checked before entry validation, as before #610: an existing date is 409 even for an invalid entry.
        var existingByDate = await _journalRepo.GetByDateAsync(dto.Date);
        if (existingByDate is not null)
        {
            return Conflict(new
            {
                message = "A journal entry already exists for this date.",
                existingEntry = await ToDtoAsync(existingByDate, dto.TimezoneOffsetMinutes)
            });
        }

        var validation = await _validator.ValidateAsync(
            new JournalEntry { Title = dto.Title, Summary = dto.Summary, Date = dto.Date });
        if (!validation.IsValid)
        {
            return BadRequest(validation.Errors);
        }

        var (entry, created) = await _journalDayService.GetOrCreateAsync(dto.Date, dto.Title, dto.Summary);
        if (!created)
        {
            // The date was free at the check above, so another request created it since: a lost race.
            return Conflict(new
            {
                message = "A journal entry for this date was created by another request.",
                existingEntry = await ToDtoAsync(entry, dto.TimezoneOffsetMinutes),
            });
        }

        IReadOnlyList<int> moved = [];

        // Carry-forward only when the entry is the user's today and an offset was supplied (no UTC fallback).
        // The service carries and re-reads the entry.
        if (dto.TimezoneOffsetMinutes.HasValue
            && dto.Date == UserDateHelper.GetUserToday(DateTime.UtcNow, dto.TimezoneOffsetMinutes))
        {
            (entry, _, moved) = await _journalDayService.GetOrStartDayAsync(dto.Date, dto.TimezoneOffsetMinutes.Value);
        }

        var response = await ToDtoAsync(entry, dto.TimezoneOffsetMinutes);
        response.MovedCount = moved.Count;
        response.MovedTaskItemIds = moved;
        return CreatedAtRoute(GetRouteEntryName, new { version = ApiVersions.V1, id = entry.Id }, response);
    }

    // GET: api/v1/JournalEntries/by-date/2026-05-04?timezoneOffsetMinutes=60
    // Read only: never creates the day and never carries tasks.
    [ProducesResponseType<JournalEntryResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("by-date/{date}")]
    public async Task<ActionResult<JournalEntryResponseDto>> GetByDate(DateOnly date, [FromQuery] JournalDayQueryDto query)
    {
        var queryValidation = await _queryValidator.ValidateAsync(query);
        if (!queryValidation.IsValid)
        {
            return BadRequest(queryValidation.Errors);
        }

        var entry = await _journalRepo.GetByDateAsync(date);
        if (entry is null)
        {
            return NotFound();
        }

        return Ok(await ToDtoAsync(entry, query.TimezoneOffsetMinutes));
    }

    // POST: api/v1/JournalEntries/by-date/2026-05-04
    // Gets or starts the day. For the caller's today (from the required offset) incomplete tasks from earlier days
    // carry forward on every call. 201 when this call created the entry, 200 when it already existed. Never 409.
    [ProducesResponseType<JournalDayResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<JournalDayResponseDto>(StatusCodes.Status201Created)]
    [HttpPost("by-date/{date}")]
    public async Task<ActionResult<JournalDayResponseDto>> StartByDate(
        DateOnly date,
        [FromBody] StartJournalDayDto? dto,
        [FromServices] IValidator<StartJournalDayDto> startValidator)
    {
        dto ??= new StartJournalDayDto();

        var validation = await startValidator.ValidateAsync(dto);
        if (!validation.IsValid)
        {
            return BadRequest(validation.Errors);
        }

        var offset = dto.TimezoneOffsetMinutes!.Value;
        var (entry, started, moved) = await _journalDayService.GetOrStartDayAsync(date, offset);

        var response = new JournalDayResponseDto
        {
            Entry = await ToDtoAsync(entry, offset),
            Started = started,
            MovedCount = moved.Count,
            MovedTaskItemIds = moved,
        };

        return started
            ? CreatedAtRoute(GetRouteEntryName, new { version = ApiVersions.V1, id = entry.Id }, response)
            : Ok(response);
    }

    // POST: api/v1/JournalEntries/5/carry-forward
    [HttpPost("{id}/carry-forward")]
    public async Task<ActionResult<CarryForwardResponseDto>> CarryForward(int id, [FromBody] CarryForwardRequestDto? dto = null)
    {
        dto ??= new CarryForwardRequestDto();

        var validation = await _carryForwardValidator.ValidateAsync(dto);
        if (!validation.IsValid)
        {
            return BadRequest(validation.Errors);
        }

        var entry = await _journalRepo.GetByIdAsync(id);
        if (entry is null)
        {
            return NotFound();
        }

        if (!dto.TimezoneOffsetMinutes.HasValue)
        {
            return Ok(new CarryForwardResponseDto { MovedCount = 0, MovedTaskItemIds = [] });
        }

        var userToday = UserDateHelper.GetUserToday(DateTime.UtcNow, dto.TimezoneOffsetMinutes);
        if (entry.Date != userToday)
        {
            return Ok(new CarryForwardResponseDto { MovedCount = 0, MovedTaskItemIds = [] });
        }

        var moved = await _journalRepo.CarryForwardIncompleteTasksAsync(id, userToday);
        return Ok(new CarryForwardResponseDto { MovedCount = moved.Count, MovedTaskItemIds = moved });
    }

    // PUT: api/v1/JournalEntries/5
    [HttpPut("{id}")]
    public async Task<ActionResult<JournalEntryResponseDto>> Update(int id, [FromBody] UpdateJournalEntryDto dto)
    {
        var existing = await _journalRepo.GetByIdAsync(id);
        if (existing is null)
        {
            return NotFound();
        }

        existing.Title = dto.Title;
        existing.Summary = dto.Summary;

        var validation = await _validator.ValidateAsync(existing);
        if (!validation.IsValid)
        {
            return BadRequest(validation.Errors);
        }

        await _journalRepo.UpdateAsync(existing);
        // Known limitation (#406): the update request carries no offset, so todoTaskItemIds in this response are
        // attributed to UTC days and may differ from GET (which honours timezoneOffsetMinutes) near day boundaries.
        return Ok(await ToDtoAsync(existing, null));
    }

    /// <summary>Appends text to an entry's summary in one atomic step.</summary>
    /// <remarks>
    /// The text is trimmed. It becomes the summary when that is null or blank, otherwise the summary is
    /// <c>existing.TrimEnd() + "\n\n" + text</c>. Concurrent appends all survive. Returns 400 when the text is blank
    /// or the combined summary would pass the 10000-character maximum (the message gives the combined length, the
    /// limit and what the existing summary and the new text each contribute; nothing is saved), and 404 for an unknown
    /// entry. The response has the shape of the PUT response.
    /// </remarks>
    [ProducesResponseType<JournalEntryResponseDto>(StatusCodes.Status200OK)]
    // POST: api/v1/JournalEntries/5/summary/append
    [HttpPost("{id}/summary/append")]
    public async Task<ActionResult<JournalEntryResponseDto>> AppendSummary(
        int id,
        [FromBody] AppendJournalSummaryDto dto,
        [FromServices] IValidator<AppendJournalSummaryDto> appendValidator)
    {
        var validation = await appendValidator.ValidateAsync(dto);
        if (!validation.IsValid)
        {
            return BadRequest(validation.Errors);
        }

        var result = await _journalRepo.AppendSummaryAsync(id, dto.Text!.Trim());
        switch (result.Status)
        {
            case AppendSummaryStatus.NotFound:
                return NotFound();
            case AppendSummaryStatus.TooLong:
                return BadRequest(new
                {
                    message = $"The summary would be {result.CombinedLength} characters, over the {AppendJournalSummaryDtoValidator.MaxSummaryLength} limit: "
                        + $"the existing summary is {result.ExistingLength} and the new text {result.TextLength}"
                        + (result.ExistingLength > 0 ? " (plus a blank line between)." : ".")
                });
        }

        var updated = await _journalRepo.GetByIdAsync(id);
        if (updated is null)
        {
            return NotFound();
        }

        // Same offset caveat as PUT (#406): the request carries none, so todoTaskItemIds use UTC days.
        return Ok(await ToDtoAsync(updated, null));
    }

    // DELETE: api/v1/JournalEntries/5
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var existing = await _journalRepo.GetByIdAsync(id);
        if (existing is null)
        {
            return NotFound();
        }

        await _journalRepo.DeleteAsync(id);
        return NoContent();
    }

    private async Task<JournalEntryResponseDto> ToDtoAsync(JournalEntry entry, int? offsetMinutes) =>
        (await ToDtosAsync([entry], offsetMinutes)).Single();

    // Every entry's todo ids come from one batched repository query, never from the raw Todos join.
    private async Task<List<JournalEntryResponseDto>> ToDtosAsync(IReadOnlyCollection<JournalEntry> entries, int? offsetMinutes)
    {
        var todoIds = await _journalRepo.GetTodoTaskItemIdsAsync(
            entries.Select(e => (e.Id, e.Date)).ToList(), offsetMinutes);
        return entries
            .Select(e => ToDto(e, todoIds.TryGetValue(e.Id, out var ids) ? ids : []))
            .ToList();
    }

    private static JournalEntryResponseDto ToDto(JournalEntry e, IReadOnlyCollection<int> todoIds) => new()
    {
        Id = e.Id,
        Title = e.Title,
        Summary = e.Summary,
        Date = e.Date,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt,
        TodoTaskItemIds = todoIds,
        LogEntries = e.LogEntries.OrderBy(l => l.CreatedAt).Select(JournalLogEntryMapper.ToDto),
    };
}
