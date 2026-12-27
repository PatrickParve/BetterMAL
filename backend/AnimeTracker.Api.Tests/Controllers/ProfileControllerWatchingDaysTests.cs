using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Taste;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Tests.Controllers;

// ProfileController's watching days read (add-profile-watching-calendar task 1.5), through the real
// ProfileWatchingDaysService over fakes, as RecapControllerTests runs the real RecapService. The
// response is written with the JSON options the controller pipeline uses (Program.cs: the web
// defaults, so camelCase, plus the string enum converter), so the names the frontend reads are pinned.
public class ProfileControllerWatchingDaysTests
{
    private static readonly JsonSerializerOptions PipelineJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static ProfileController CreateController(List<UserAnimeEntry> entries, List<ActivityLog> log) =>
        new(
            new ThrowingProfileService(),
            new ProfileWatchingDaysService(
                new FakeUserAnimeEntryRepository(entries), new FakeActivityLogRepository(log),
                new FakeTopAnimeSelectionRepository(), new UtcLocalTimeConverter()),
            new ThrowingActivityLogDeletionService());

    private static UserAnimeEntry Entry(int id) =>
        new()
        {
            AnimeId = id,
            Anime = new AnimeMetadata { Id = id, Title = $"Anime {id}", EnglishTitle = $"English {id}", PictureUrl = $"https://img.test/{id}.jpg" },
            Status = WatchStatus.Watching,
        };

    [Fact]
    public async Task GetWatchingDays_ReturnsEveryYearAndItsAnimeInCamelCase()
    {
        List<ActivityLog> log =
        [
            new()
            {
                Id = 1, AnimeId = 1, Timestamp = new DateTimeOffset(2026, 5, 4, 12, 0, 0, TimeSpan.Zero),
                ChangeType = ActivityChangeType.EpisodeIncremented, ChangeDetail = ActivityDetail.Episode(6), PreviousEpisodesWatched = 0,
            },
        ];

        var result = await CreateController([Entry(1), Entry(2)], log).GetWatchingDays(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(200, ok.StatusCode);
        Assert.IsType<ProfileWatchingDaysDto>(ok.Value);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value, PipelineJson));
        var root = json.RootElement;
        Assert.Equal(["years", "items"], root.EnumerateObject().Select(p => p.Name));

        var year = Assert.Single(root.GetProperty("years").EnumerateArray());
        Assert.Equal(2026, year.GetProperty("year").GetInt32());
        var day = Assert.Single(year.GetProperty("watchingDays").GetProperty("days").EnumerateArray());
        Assert.Equal("2026-05-04", day.GetProperty("date").GetString());
        Assert.Equal(6, day.GetProperty("episodes").GetInt32());
        Assert.Equal(1, Assert.Single(day.GetProperty("anime").EnumerateArray()).GetProperty("animeId").GetInt32());
        Assert.Equal("2026-05-04", Assert.Single(year.GetProperty("watchingDays").GetProperty("topDays").EnumerateArray()).GetString());

        var item = Assert.Single(root.GetProperty("items").EnumerateArray());
        Assert.Equal(
            ["animeId", "title", "englishTitle", "pictureUrl"],
            item.EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, item.GetProperty("animeId").GetInt32());
        Assert.Equal("Anime 1", item.GetProperty("title").GetString());
        Assert.Equal("English 1", item.GetProperty("englishTitle").GetString());
        Assert.Equal("https://img.test/1.jpg", item.GetProperty("pictureUrl").GetString());
    }

    [Fact]
    public async Task GetWatchingDays_NothingWatchedIsAWellFormedEmptyResponseRatherThanAnError()
    {
        var result = await CreateController([Entry(1)], []).GetWatchingDays(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(200, ok.StatusCode);
        Assert.Equal("""{"years":[],"items":[]}""", JsonSerializer.Serialize(ok.Value, PipelineJson));
    }

    private sealed class ThrowingActivityLogDeletionService : IActivityLogDeletionService
    {
        public Task DeleteAsync(IReadOnlyCollection<Guid> logIds, CancellationToken ct = default) => throw new NotImplementedException();
    }

    // The profile's other reads have no part in this one.
    private sealed class ThrowingProfileService : IProfileService
    {
        public Task<ProfileDto> GetProfileAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityHistoryItemDto>> GetActivityHistoryAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityFeedItemDto>> GetRecentActivityAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TopAnimeSectionDto> GetTopAnimeSectionAsync(string mediaType, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RewatchedSectionDto> GetRewatchedSectionAsync(string mediaType, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TopSeriesSectionDto> GetTopSeriesSectionAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RewatchedSeriesSectionDto> GetRewatchedSeriesSectionAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TimeSpentSeriesSectionDto> GetTimeSpentSeriesSectionAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TasteSectionDto> GetTasteSectionAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeUserAnimeEntryRepository(List<UserAnimeEntry> entries) : IUserAnimeEntryRepository
    {
        public Task<UserAnimeEntry?> GetByAnimeIdAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<UserAnimeEntry>> GetAllAsync(CancellationToken ct = default) => Task.FromResult(entries);
        public Task<(int PendingCount, int HeldCount, DateTimeOffset? LastSyncedAt)> GetSyncStatusAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeTopAnimeSelectionRepository : ITopAnimeSelectionRepository
    {
        public Task<List<int>> GetOrderedAnimeIdsAsync(CancellationToken ct = default) => Task.FromResult(new List<int>());
        public Task ReplaceOrderAsync(IReadOnlyList<int> editedIds, CancellationToken ct = default) => throw new NotImplementedException();
        public Task ReplaceAllAsync(IReadOnlyList<int> animeIds, DateTimeOffset modifiedAt, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DateTimeOffset?> GetModifiedAtAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeActivityLogRepository(List<ActivityLog> rows) : IActivityLogRepository
    {
        public Task<List<ActivityLog>> GetEpisodeProgressInRangeAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
            Task.FromResult(rows
                .Where(r => r.ChangeType == ActivityChangeType.EpisodeIncremented && r.Timestamp >= fromUtc && r.Timestamp < toUtc)
                .OrderBy(r => r.Timestamp)
                .ThenBy(r => r.Id)
                .ToList());

        public Task<List<ActivityLog>> GetRecentAsync(int count, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetSinceAsync(DateTimeOffset cutoffUtc, int maxRows, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetAllAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetAllOldestFirstAsync(CancellationToken ct = default) =>
            Task.FromResult(rows.OrderBy(r => r.Timestamp).ThenBy(r => r.Id).ToList());
    }

    private sealed class UtcLocalTimeConverter : IBroadcastLocalTimeConverter
    {
        public DateOnly GetStartOfWeek(DateOnly referenceDate) => referenceDate;
        public DateOnly GetLocalDate(DateTimeOffset instantUtc) => DateOnly.FromDateTime(instantUtc.UtcDateTime);
        public TimeOnly GetLocalTime(DateTimeOffset instantUtc) => TimeOnly.FromDateTime(instantUtc.UtcDateTime);
        public DateTimeOffset LocalMidnightUtc(DateOnly localDate) => new(localDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        public (DayOfWeek LocalDayOfWeek, TimeOnly LocalTime) ConvertBroadcastSlot(DayOfWeek jstDayOfWeek, TimeOnly jstTime, DateTimeOffset referenceUtc) =>
            (jstDayOfWeek, jstTime);
    }
}
