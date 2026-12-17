using AnimeTracker.Api.Services.Recap;

namespace AnimeTracker.Api.Tests.Services.Recap;

// RecapPeriod (tasks.md 2.1): pure resolution from mode + parameters to a
// date range and to the years/(year, season) points a period covers.
public class RecapPeriodTests
{
    [Fact]
    public void MultiYearResolvesToFullInclusiveRange()
    {
        var period = RecapPeriod.MultiYear(2011, 2020);

        Assert.Equal((new DateOnly(2011, 1, 1), new DateOnly(2020, 12, 31)), period.DateRange);
    }

    [Fact]
    public void YearlyResolvesToOneCalendarYear()
    {
        var period = RecapPeriod.Yearly(2022);

        Assert.Equal((new DateOnly(2022, 1, 1), new DateOnly(2022, 12, 31)), period.DateRange);
    }

    [Fact]
    public void SeasonResolvesToItsQuarter()
    {
        var period = RecapPeriod.OfSeason(2019, "fall");

        Assert.Equal((new DateOnly(2019, 10, 1), new DateOnly(2019, 12, 31)), period.DateRange);
    }

    [Fact]
    public void MultiYearOfOneYearCoversJustThatYear()
    {
        var period = RecapPeriod.MultiYear(2022, 2022);

        Assert.Equal((new DateOnly(2022, 1, 1), new DateOnly(2022, 12, 31)), period.DateRange);
    }

    // Spec scenario "Reversed multi-year bounds": the two bounds are treated
    // as an inclusive range in ascending order rather than producing an
    // empty period.
    [Fact]
    public void ReversedMultiYearBoundsNormaliseToAscending()
    {
        var reversed = RecapPeriod.MultiYear(2020, 2011);
        var ascending = RecapPeriod.MultiYear(2011, 2020);

        Assert.Equal(ascending.DateRange, reversed.DateRange);
        Assert.Equal(2011, reversed.StartYear);
        Assert.Equal(2020, reversed.EndYear);
    }

    [Fact]
    public void YearsSpansEveryCalendarYearInclusive()
    {
        var period = RecapPeriod.MultiYear(2018, 2020);

        Assert.Equal([2018, 2019, 2020], period.Years);
    }

    [Fact]
    public void SeasonPointsForAYearlyPeriodIsItsFourSeasons()
    {
        var period = RecapPeriod.Yearly(2022);

        Assert.Equal(
            [(2022, "winter"), (2022, "spring"), (2022, "summer"), (2022, "fall")],
            period.SeasonPoints);
    }

    [Fact]
    public void SeasonPointsForASeasonPeriodIsJustItself()
    {
        var period = RecapPeriod.OfSeason(2019, "fall");

        Assert.Equal([(2019, "fall")], period.SeasonPoints);
    }

    // year-wrapped "A year's Wrapped covers 20 December to 19 December" (add-year-wrapped
    // design.md D1, tasks.md 1.1).

    [Fact]
    public void AWrappedRunsFromThe20thOfDecemberBeforeToThe19thOfDecember()
    {
        var period = RecapPeriod.Wrapped(2026);

        Assert.Equal((new DateOnly(2025, 12, 20), new DateOnly(2026, 12, 19)), period.DateRange);
        Assert.Equal(RecapMode.Wrapped, period.Mode);
    }

    [Fact]
    public void AWrappedAcrossALeapYearsFebruaryHoldsItsTwentyNinth()
    {
        var period = RecapPeriod.Wrapped(2028);

        Assert.Equal((new DateOnly(2027, 12, 20), new DateOnly(2028, 12, 19)), period.DateRange);
        // 366 days, inclusive: 29 February 2028 is inside it.
        Assert.Equal(366, period.DateRange.End.DayNumber - period.DateRange.Start.DayNumber + 1);
    }

    [Fact]
    public void AWrappedsYearsIsItsOwnYearAlone()
    {
        Assert.Equal([2026], RecapPeriod.Wrapped(2026).Years);
    }

    [Fact]
    public void AWrappedsSeasonPointsAreTheFourSeasonsOfItsYear()
    {
        Assert.Equal(
            [(2026, "winter"), (2026, "spring"), (2026, "summer"), (2026, "fall")],
            RecapPeriod.Wrapped(2026).SeasonPoints);
    }

    [Fact]
    public void TheWrappedModeIsNotARecapMode()
    {
        Assert.False(RecapMode.IsSupported(RecapMode.Wrapped));
        Assert.DoesNotContain(RecapMode.Wrapped, RecapMode.SupportedValues);
    }

    // The years list buckets a local date by the Wrapped it belongs to (design.md D3).
    [Theory]
    [InlineData(2026, 12, 19, 2026)]
    [InlineData(2026, 12, 20, 2027)]
    [InlineData(2026, 12, 31, 2027)]
    [InlineData(2027, 1, 1, 2027)]
    [InlineData(2026, 11, 20, 2026)]
    public void ALocalDateBelongsToTheWrappedWhosePeriodHoldsIt(int year, int month, int day, int expected)
    {
        var date = new DateOnly(year, month, day);

        Assert.Equal(expected, RecapPeriod.WrappedYearOf(date));

        var (start, end) = RecapPeriod.Wrapped(expected).DateRange;
        Assert.InRange(date, start, end);
    }

    // A Wrapped may be opened once its period has ended (make-wrapped-a-full-screen-page D2).
    [Theory]
    [InlineData(2026, 2026, 1, 1, false)]
    [InlineData(2026, 2026, 12, 17, false)]
    [InlineData(2026, 2026, 12, 19, false)]
    [InlineData(2026, 2026, 12, 20, true)]
    [InlineData(2026, 2027, 1, 5, true)]
    [InlineData(2025, 2026, 1, 1, true)]
    [InlineData(2025, 2026, 12, 19, true)]
    [InlineData(2025, 2026, 12, 20, true)]
    [InlineData(2027, 2026, 12, 31, false)]
    [InlineData(2027, 2027, 12, 19, false)]
    public void AWrappedIsAvailableOnceItsPeriodHasEnded(int year, int todayYear, int month, int day, bool expected)
    {
        Assert.Equal(expected, RecapPeriod.WrappedAvailable(year, new DateOnly(todayYear, month, day)));
    }

    [Fact]
    public void AnAvailableWrappedsPeriodEndsBeforeToday()
    {
        // The rule and the period agree: an available year's last day has passed.
        for (var day = new DateOnly(2026, 11, 1); day <= new DateOnly(2027, 1, 31); day = day.AddDays(1))
            foreach (var year in new[] { 2025, 2026, 2027 })
                Assert.Equal(RecapPeriod.Wrapped(year).DateRange.End < day, RecapPeriod.WrappedAvailable(year, day));
    }
}
