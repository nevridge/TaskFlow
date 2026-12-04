using TaskFlow.Api.DTOs;
using TaskFlow.Api.Validators;

namespace TaskFlow.Api.Tests.Validators;

public class StartJournalDayDtoValidatorTests
{
    private readonly StartJournalDayDtoValidator _validator = new();

    [Theory]
    [InlineData(-720)]
    [InlineData(0)]
    [InlineData(840)]
    public async Task Validate_ShouldPass_WhenOffsetIsInRange(int offset)
    {
        var result = await _validator.ValidateAsync(new StartJournalDayDto { TimezoneOffsetMinutes = offset });

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData(-721)]
    [InlineData(841)]
    public async Task Validate_ShouldFail_WhenOffsetIsOutOfRange(int offset)
    {
        var result = await _validator.ValidateAsync(new StartJournalDayDto { TimezoneOffsetMinutes = offset });

        Assert.Single(result.Errors, e => e.ErrorMessage == TimezoneOffsetBounds.Message);
    }

    [Fact]
    public async Task Validate_ShouldFail_WhenOffsetIsMissing_NotTreatedAsZero()
    {
        var result = await _validator.ValidateAsync(new StartJournalDayDto());

        Assert.False(result.IsValid);
        Assert.Single(result.Errors, e => e.PropertyName == "TimezoneOffsetMinutes");
    }
}
