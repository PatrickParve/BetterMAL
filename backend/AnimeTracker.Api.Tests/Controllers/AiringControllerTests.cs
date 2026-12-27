using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Jobs;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Tests.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.Scheduling;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Tests.Controllers;

// AiringController.GetWeek (design D8, tasks.md 2.4): a week outside
// AiringWeekRange is refused with a 400 before the schedule is read; a week
// inside it, or an absent one, reaches the service as usual.
public class AiringControllerTests
{
    [Theory]
    [InlineData(1916, 12, 31)]
    [InlineData(9999, 12, 31)]
    public async Task GetWeek_ARequestedWeekOutsideTheRangeIsRejectedWithoutReachingTheService(int year, int month, int day)
    {
        var service = new RecordingAiringScheduleService();
        var controller = MakeController(service);

        var result = await controller.GetWeek(new DateOnly(year, month, day), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Requests);
    }

    // The range moves on with the app's year, and no sooner
    // (add-time-zone-setting-and-fix-dates design D11).
    [Fact]
    public async Task GetWeek_TheYearAfterNextIsRejectedOnTheLastDayOfTheYear()
    {
        var service = new RecordingAiringScheduleService();
        var controller = ControllerAt("2026-12-31T23:59+02:00", service);

        var result = await controller.GetWeek(new DateOnly(2028, 1, 1), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(service.Requests);
    }

    [Theory]
    [InlineData("2026-12-31T23:59+02:00", 2027)]
    // By UTC it is still 2026.
    [InlineData("2027-01-01T00:01+02:00", 2028)]
    public async Task GetWeek_TheLastDayOfNextYearIsPassedThroughToTheService(string now, int nextYear)
    {
        var service = new RecordingAiringScheduleService();
        var controller = ControllerAt(now, service);

        var result = await controller.GetWeek(new DateOnly(nextYear, 12, 31), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(new DateOnly(nextYear, 12, 31), Assert.Single(service.Requests));
    }

    [Fact]
    public async Task GetWeek_TheArchiveFloorIsPassedThroughToTheService()
    {
        var service = new RecordingAiringScheduleService();
        var controller = MakeController(service);

        var result = await controller.GetWeek(new DateOnly(1917, 1, 1), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(new DateOnly(1917, 1, 1), Assert.Single(service.Requests));
    }

    [Fact]
    public async Task GetWeek_ANullWeekIsNeverCheckedAndReachesTheService()
    {
        var service = new RecordingAiringScheduleService();
        var controller = MakeController(service);

        var result = await controller.GetWeek(null, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Null(Assert.Single(service.Requests));
    }

    private static AiringController MakeController(IAiringScheduleService service) =>
        new(service, new AiringFullRefreshTrigger(), new AiringFullRefreshProgress(), new FakeBroadcastLocalTimeConverter());

    private static AiringController ControllerAt(string now, IAiringScheduleService service) =>
        new(service, new AiringFullRefreshTrigger(), new AiringFullRefreshProgress(), new BroadcastLocalTimeConverter(),
            new SettableClock(AppTimeZoneKit.Utc(now)));

    private sealed class RecordingAiringScheduleService : IAiringScheduleService
    {
        public List<DateOnly?> Requests { get; } = [];

        public Task<AiringWeekDto> GetWeekAsync(DateOnly? weekReferenceDate, CancellationToken ct = default)
        {
            Requests.Add(weekReferenceDate);
            var weekStart = weekReferenceDate ?? new DateOnly(2026, 9, 21);
            return Task.FromResult(new AiringWeekDto(weekStart, weekStart.AddDays(6), []));
        }
    }

    private sealed class FakeBroadcastLocalTimeConverter : IBroadcastLocalTimeConverter
    {
        public DateOnly GetStartOfWeek(DateOnly referenceDate) => referenceDate;
        public DateOnly GetLocalDate(DateTimeOffset instantUtc) => DateOnly.FromDateTime(instantUtc.UtcDateTime);
        public TimeOnly GetLocalTime(DateTimeOffset instantUtc) => TimeOnly.FromDateTime(instantUtc.UtcDateTime);
        public DateTimeOffset LocalMidnightUtc(DateOnly localDate) => new(localDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        public (DayOfWeek LocalDayOfWeek, TimeOnly LocalTime) ConvertBroadcastSlot(DayOfWeek jstDayOfWeek, TimeOnly jstTime, DateTimeOffset referenceUtc) =>
            (jstDayOfWeek, jstTime);
    }
}
