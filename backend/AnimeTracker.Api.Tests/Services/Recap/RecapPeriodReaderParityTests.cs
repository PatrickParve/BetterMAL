using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;

namespace AnimeTracker.Api.Tests.Services.Recap;

/// <summary>add-year-wrapped design.md D1 (tasks.md 1.2): the first half of
/// <c>RecapService.GetRecapAsync</c> moved into <see cref="RecapPeriodReader"/>, and the
/// recap must answer exactly as before. Each case reads one recap of <see
/// cref="RecapWorld"/> through the real repositories and the app's time zone, and
/// compares its JSON with the JSON the recap gave before the move, captured into
/// <c>Fixtures/recap-parity/</c> from commit b71b8500.
/// <para>A later change that means to alter the recap's answer re-captures them: run
/// this class with <c>RECAP_PARITY_CAPTURE_DIR</c> set to that folder, which writes
/// the files instead of comparing, and review the diff.</para></summary>
public class RecapPeriodReaderParityTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NewLine = "\n",
        Converters = { new JsonStringEnumConverter() },
    };

    [Theory]
    [InlineData("yearly-2025-watched", RecapMode.Yearly, 2025, 2025, null, RecapTimeFilter.Watched)]
    [InlineData("yearly-2025-aired", RecapMode.Yearly, 2025, 2025, null, RecapTimeFilter.Aired)]
    [InlineData("season-2025-summer-watched", RecapMode.Season, 2025, 2025, "summer", RecapTimeFilter.Watched)]
    [InlineData("season-2025-summer-aired", RecapMode.Season, 2025, 2025, "summer", RecapTimeFilter.Aired)]
    [InlineData("multiyear-2023-2025-watched", RecapMode.MultiYear, 2023, 2025, null, RecapTimeFilter.Watched)]
    [InlineData("multiyear-2023-2025-aired", RecapMode.MultiYear, 2023, 2025, null, RecapTimeFilter.Aired)]
    public async Task TheRecapAnswersAsItDidBeforeItsReaderWasExtracted(
        string name, string mode, int fromYear, int toYear, string? season, string filter)
    {
        using var db = RecapWorld.CreateDb();
        await RecapWorld.SeedAsync(db);
        var service = new RecapService(
            new UserAnimeEntryRepository(db), new ActivityLogRepository(db), new TopAnimeSelectionRepository(db),
            new BroadcastLocalTimeConverter());
        var period = mode switch
        {
            RecapMode.Yearly => RecapPeriod.Yearly(fromYear),
            RecapMode.Season => RecapPeriod.OfSeason(fromYear, season!),
            _ => RecapPeriod.MultiYear(fromYear, toYear),
        };

        var json = JsonSerializer.Serialize(await service.GetRecapAsync(period, filter), JsonOptions);

        if (Environment.GetEnvironmentVariable("RECAP_PARITY_CAPTURE_DIR") is { Length: > 0 } captureDir)
        {
            await File.WriteAllTextAsync(Path.Combine(captureDir, $"{name}.json"), json + "\n");
            return;
        }

        var expected = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Services", "Recap", "Fixtures", "recap-parity", $"{name}.json"));
        Assert.Equal(expected.Replace("\r\n", "\n").TrimEnd('\n'), json);
    }

    // The world gives each case something to compare: a case whose recap were empty
    // would pass against an empty capture whatever the reader did.
    [Fact]
    public async Task EveryCaseHoldsAnimeHotTakesAndWatchingDays()
    {
        using var db = RecapWorld.CreateDb();
        await RecapWorld.SeedAsync(db);
        var service = new RecapService(
            new UserAnimeEntryRepository(db), new ActivityLogRepository(db), new TopAnimeSelectionRepository(db),
            new BroadcastLocalTimeConverter());

        var watched = await service.GetRecapAsync(RecapPeriod.Yearly(2025), RecapTimeFilter.Watched);
        var aired = await service.GetRecapAsync(RecapPeriod.MultiYear(2023, 2025), RecapTimeFilter.Aired);
        var season = await service.GetRecapAsync(RecapPeriod.OfSeason(2025, "summer"), RecapTimeFilter.Watched);

        Assert.True(watched.Items.Count >= 8);
        Assert.NotEmpty(watched.Stats.HotTakes);
        Assert.NotNull(watched.Highlights.WatchingDays);
        Assert.NotEmpty(aired.SeasonRanking);
        Assert.NotEmpty(aired.YearRanking);
        Assert.NotEmpty(season.Items);
    }
}
