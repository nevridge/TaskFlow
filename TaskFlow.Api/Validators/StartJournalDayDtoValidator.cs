using FluentValidation;
using TaskFlow.Api.DTOs;

namespace TaskFlow.Api.Validators;

public class StartJournalDayDtoValidator : AbstractValidator<StartJournalDayDto>
{
    public StartJournalDayDtoValidator()
    {
        RuleFor(x => x.TimezoneOffsetMinutes)
            .NotNull().WithMessage("timezoneOffsetMinutes is required.");

        RuleFor(x => x.TimezoneOffsetMinutes)
            .InclusiveBetween(TimezoneOffsetBounds.MinMinutes, TimezoneOffsetBounds.MaxMinutes)
            .When(x => x.TimezoneOffsetMinutes.HasValue)
            .WithMessage(TimezoneOffsetBounds.Message);
    }
}
