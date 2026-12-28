using System.Linq.Expressions;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Sync;
using AnimeTracker.Api.Tests.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Entries;

// design.md D5/D6 (refine-sync-status-and-episode-totals tasks.md 5.1-5.4/9.6):
// AiringWatchStatusService.SettleAsync, both directions — re-open (a
// Completed entry on a still-airing anime that hasn't watched the published
// total returns to Watching) and complete (a Watching entry that already
// covers the full run completes, the case where the total arrives after the
// viewing).
public class AiringWatchStatusServiceTests
{
    private static AnimeTrackerDbContext CreateDb(string? name = null, params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString());
        if (interceptors.Length > 0)
            builder.AddInterceptors(interceptors);
        return new AnimeTrackerDbContext(builder.Options);
    }

    private static AiringWatchStatusService CreateService(
        AnimeTrackerDbContext db, IEntrySyncScheduler? syncScheduler = null,
        IBroadcastLocalTimeConverter? localTimeConverter = null, TimeProvider? clock = null) =>
        new(
            db,
            syncScheduler ?? new RecordingEntrySyncScheduler(),
            localTimeConverter ?? new BroadcastLocalTimeConverter(),
            NullLogger<AiringWatchStatusService>.Instance,
            clock ?? new SettableClock(LocalDayKit.JustAfterMidnight));

    private static async Task<List<UserAnimeEntry>> ReadUntrackedAsync(AnimeTrackerDbContext db) =>
        await db.UserAnimeEntries.AsNoTracking().Include(e => e.Anime).ToListAsync();

    private static UserAnimeEntry AddEntry(
        AnimeTrackerDbContext db, int animeId, WatchStatus status, string airingStatus, int? totalEpisodes, int episodesWatched)
    {
        var anime = new AnimeMetadata { Id = animeId, Title = $"Show {animeId}", AiringStatus = airingStatus, TotalEpisodes = totalEpisodes };
        db.AnimeMetadata.Add(anime);
        var entry = new UserAnimeEntry { AnimeId = animeId, Anime = anime, Status = status, EpisodesWatched = episodesWatched };
        db.UserAnimeEntries.Add(entry);
        return entry;
    }

    // --- Complete direction ---

    [Fact]
    public async Task CompletesAWatchingEntryOnceItsTotalBecomesKnownAndFillsAMissingFinishDate()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 12 });
        await db.SaveChangesAsync();

        var syncScheduler = new RecordingEntrySyncScheduler();
        var service = CreateService(db, syncScheduler);

        var entries = await ReadUntrackedAsync(db);
        await service.SettleAsync(entries, new Dictionary<int, int>());

        Assert.Equal(WatchStatus.Completed, entries[0].Status);
        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(WatchStatus.Completed, stored.Status);
        Assert.NotNull(stored.CompletedAt);
        Assert.True(stored.PendingSync);
        Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
        Assert.Equal([1], syncScheduler.ScheduledAnimeIds);
    }

    [Fact]
    public async Task PreservesAnExistingFinishDateWhenCompletingAgain()
    {
        using var db = CreateDb();
        var oldFinish = new DateOnly(2023, 1, 1);
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 12, CompletedAt = oldFinish,
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await service.SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(WatchStatus.Completed, stored.Status);
        Assert.Equal(oldFinish, stored.CompletedAt); // never overwritten
    }

    [Fact]
    public async Task ARewatchingEntryIsLeftAloneEvenAtTheTotal()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Rewatching, EpisodesWatched = 12 });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await service.SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(WatchStatus.Rewatching, stored.Status);
        Assert.Empty(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
    }

    [Fact]
    public async Task AWatchingEntryWithAnUnknownTotalIsLeftAlone()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "currently_airing", TotalEpisodes = null };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 12 });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await service.SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(WatchStatus.Watching, stored.Status);
        Assert.Empty(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
    }

    [Fact]
    public async Task CompletingIsIdempotent()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 12 });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        // Two independent reads, as two separate page loads would produce.
        await service.SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());
        await service.SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
    }

    // The episodes were all marked before, so there is no count to hold.
    [Fact]
    public async Task ItsCompletionNamesTheStatusBeforeItAndHoldsNoCount()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        await db.SaveChangesAsync();

        await CreateService(db).SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        var record = await db.ActivityLogs.SingleAsync();
        Assert.Equal(
            (ActivityChangeType.Completed, "Completed from Watching", null),
            (record.ChangeType, record.ChangeDetail, record.PreviousEpisodesWatched));
    }

    // The finish date is the app's local day, that of its log record
    // (add-time-zone-setting-and-fix-dates design D5).

    [Theory]
    [MemberData(nameof(LocalDayKit.FirstAndLastMinute), MemberType = typeof(LocalDayKit))]
    public async Task CompletesOnTheLocalDayOfItsRecord(string zone, string now)
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        await db.SaveChangesAsync();
        var converter = LocalDayKit.ConverterIn(zone);

        await CreateService(db, localTimeConverter: converter, clock: new SettableClock(AppTimeZoneKit.Utc(now)))
            .SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        Assert.Equal(LocalDayKit.Day, (await db.UserAnimeEntries.AsNoTracking().SingleAsync()).CompletedAt);
        Assert.Equal(LocalDayKit.Day, converter.GetLocalDate((await db.ActivityLogs.SingleAsync()).Timestamp));
    }

    [Fact]
    public async Task AFinishDateAndItsRecordComeFromOneReadOfTheClock()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        await db.SaveChangesAsync();
        // Midnight passes between a first read of the clock and a second one.
        var clock = new MovingClock(AppTimeZoneKit.Utc("2026-09-21T23:59+03:00"));

        await CreateService(db, clock: clock).SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync();
        var record = await db.ActivityLogs.SingleAsync();
        Assert.Equal(stored.CompletedAt, new BroadcastLocalTimeConverter().GetLocalDate(record.Timestamp));
    }

    // A stored start date can be later than today for a few hours after a move
    // to a time zone further west.
    [Fact]
    public async Task LeavesTheFinishDateEmptyBeforeAStartDateStillToCome()
    {
        using var db = CreateDb();
        var startedAt = LocalDayKit.Day.AddDays(1);
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12).StartedAt = startedAt;
        await db.SaveChangesAsync();

        await CreateService(db).SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync();
        Assert.Equal(WatchStatus.Completed, stored.Status);
        Assert.Equal(startedAt, stored.StartedAt);
        Assert.Null(stored.CompletedAt);
    }

    // --- The day of my last episode (fix-log-records-rewatches-and-undo design D7) ---

    // Two days before the anime is completed, at an hour whose local day isn't UTC's.
    private static readonly DateTimeOffset TwoDaysBefore = LocalDayKit.JustAfterMidnight.AddDays(-2);

    private static void AddRecord(AnimeTrackerDbContext db, int animeId, DateTimeOffset at, ActivityChangeType type, string detail, int? from = null) =>
        db.ActivityLogs.Add(new ActivityLog { AnimeId = animeId, Timestamp = at, ChangeType = type, ChangeDetail = detail, PreviousEpisodesWatched = from });

    private static void AddRaise(AnimeTrackerDbContext db, int animeId, DateTimeOffset at, int from, int to) =>
        AddRecord(db, animeId, at, ActivityChangeType.EpisodeIncremented, ActivityDetail.Episode(to), from);

    // Completes anime 1, whose log the test has written, and gives its finish date with the text
    // of the records that came of it.
    private static async Task<(DateOnly? FinishedOn, string?[] Records)> CompleteAsync(AnimeTrackerDbContext db)
    {
        await db.SaveChangesAsync();
        var before = await db.ActivityLogs.CountAsync();

        await CreateService(db).SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync();
        Assert.Equal(WatchStatus.Completed, stored.Status);
        var records = (await db.ActivityLogs.OrderBy(l => l.Id).ToListAsync()).Skip(before).ToList();
        Assert.All(records, r => Assert.Equal(LocalDayKit.JustAfterMidnight, r.Timestamp));
        return (stored.CompletedAt, records.Select(r => r.ChangeDetail).ToArray());
    }

    [Fact]
    public async Task TheFinishDateIsTheDayOfMyLastEpisodeAndIsRecorded()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        AddRaise(db, 1, TwoDaysBefore.AddDays(-7), 0, 11);
        AddRaise(db, 1, TwoDaysBefore, 11, 12);

        var (finishedOn, records) = await CompleteAsync(db);

        Assert.Equal(new DateOnly(2026, 9, 19), finishedOn);
        Assert.Equal(["Completed from Watching", "Finish date 2026-09-19"], records);
    }

    [Fact]
    public async Task ALastEpisodeMarkedTodayGivesTodayWithoutARecord()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        AddRaise(db, 1, LocalDayKit.JustAfterMidnight.AddSeconds(-30), 11, 12);

        var (finishedOn, records) = await CompleteAsync(db);

        Assert.Equal(LocalDayKit.Day, finishedOn);
        Assert.Equal(["Completed from Watching"], records);
    }

    public static TheoryData<ActivityChangeType, string> WhatBeginsAWatch => new()
    {
        { ActivityChangeType.StatusChanged, "Completed -> Rewatching" },
        { ActivityChangeType.StatusChanged, "OnHold -> Rewatching" },
        { ActivityChangeType.Removed, "Removed from list" },
    };

    [Theory]
    [MemberData(nameof(WhatBeginsAWatch))]
    public async Task AnEpisodeOfAnEarlierWatchIsNotTheLastOne(ActivityChangeType type, string detail)
    {
        using var none = CreateDb();
        using var one = CreateDb();
        foreach (var db in new[] { none, one })
        {
            AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
            AddRaise(db, 1, TwoDaysBefore.AddDays(-7), 0, 12);
            AddRecord(db, 1, TwoDaysBefore.AddDays(-6), type, detail);
        }
        AddRaise(one, 1, TwoDaysBefore, 0, 12);

        // The log has no episode of this watch.
        Assert.Equal((LocalDayKit.Day, "Completed from Watching"), Flat(await CompleteAsync(none)));
        Assert.Equal((new DateOnly(2026, 9, 19), "Completed from Watching, Finish date 2026-09-19"), Flat(await CompleteAsync(one)));

        static (DateOnly?, string) Flat((DateOnly? FinishedOn, string?[] Records) result) =>
            (result.FinishedOn, string.Join(", ", result.Records));
    }

    [Fact]
    public async Task OnlyARaiseIsAnEpisodeAndNothingElseBeginsAWatch()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        AddRaise(db, 1, TwoDaysBefore, 11, 12);
        // A sync put the count back since the lowering.
        AddRaise(db, 1, TwoDaysBefore.AddDays(1), 12, 10);
        AddRecord(db, 1, TwoDaysBefore.AddDays(1), ActivityChangeType.StatusChanged, "OnHold -> Watching");
        AddRecord(db, 1, TwoDaysBefore.AddDays(1), ActivityChangeType.ScoreChanged, "Score 8");

        Assert.Equal(new DateOnly(2026, 9, 19), (await CompleteAsync(db)).FinishedOn);
    }

    [Fact]
    public async Task TheLogIsReadInTheOrderOfItsTimesAndThenOfItsRecords()
    {
        using var stored = CreateDb();
        AddEntry(stored, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        AddRaise(stored, 1, TwoDaysBefore, 11, 12);
        AddRaise(stored, 1, TwoDaysBefore.AddDays(-7), 0, 11);

        // One edit: what it did to the count before the rewatch isn't of the rewatch.
        using var sameEdit = CreateDb();
        AddEntry(sameEdit, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        AddRaise(sameEdit, 1, TwoDaysBefore, 11, 12);
        AddRecord(sameEdit, 1, TwoDaysBefore, ActivityChangeType.StatusChanged, "Completed -> Rewatching");

        Assert.Equal(new DateOnly(2026, 9, 19), (await CompleteAsync(stored)).FinishedOn);
        Assert.Equal(LocalDayKit.Day, (await CompleteAsync(sameEdit)).FinishedOn);
    }

    [Fact]
    public async Task NoFinishDateIsEarlierThanTheStartDate()
    {
        using var before = CreateDb();
        using var sameDay = CreateDb();
        AddEntry(before, 1, WatchStatus.Watching, "finished_airing", 12, 12).StartedAt = new DateOnly(2026, 9, 20);
        AddEntry(sameDay, 1, WatchStatus.Watching, "finished_airing", 12, 12).StartedAt = new DateOnly(2026, 9, 19);
        AddRaise(before, 1, TwoDaysBefore, 11, 12);
        AddRaise(sameDay, 1, TwoDaysBefore, 11, 12);

        var (finishedOn, records) = await CompleteAsync(before);

        Assert.Null(finishedOn);
        Assert.Equal(["Completed from Watching"], records);
        Assert.Equal(new DateOnly(2026, 9, 19), (await CompleteAsync(sameDay)).FinishedOn);
    }

    [Fact]
    public async Task AFinishDateThatIsThereIsKeptAndNotRecorded()
    {
        using var db = CreateDb();
        var oldFinish = new DateOnly(2023, 1, 1);
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12).CompletedAt = oldFinish;
        AddRaise(db, 1, TwoDaysBefore, 11, 12);

        var (finishedOn, records) = await CompleteAsync(db);

        Assert.Equal(oldFinish, finishedOn);
        Assert.Equal(["Completed from Watching"], records);
    }

    [Fact]
    public async Task SeveralCompletionsReadTheLogOnceAndEachTakesItsOwnDay()
    {
        var queries = new LogQueries();
        using var db = CreateDb(queries);
        for (var animeId = 1; animeId <= 4; animeId++)
        {
            AddEntry(db, animeId, WatchStatus.Watching, "finished_airing", 12, 12);
            if (animeId < 4)
                AddRaise(db, animeId, TwoDaysBefore.AddDays(-animeId), 11, 12);
        }
        await db.SaveChangesAsync();
        var entries = await ReadUntrackedAsync(db);

        await CreateService(db).SettleAsync(entries, new Dictionary<int, int>());

        Assert.Equal(1, queries.Count);
        var finished = await db.UserAnimeEntries.AsNoTracking().OrderBy(e => e.AnimeId).Select(e => e.CompletedAt).ToListAsync();
        Assert.Equal([new(2026, 9, 18), new(2026, 9, 17), new(2026, 9, 16), LocalDayKit.Day], finished);
    }

    [Fact]
    public async Task TheLogIsNotReadWhereNoFinishDateIsNeeded()
    {
        var queries = new LogQueries();
        using var db = CreateDb(queries);
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12).CompletedAt = new DateOnly(2023, 1, 1);
        AddEntry(db, 2, WatchStatus.Completed, "currently_airing", 24, 12); // re-opens
        await db.SaveChangesAsync();

        await CreateService(db).SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int> { [2] = 13 });

        Assert.Equal(0, queries.Count);
    }

    [Fact]
    public async Task AConflictDropsTheRecordOfTheFinishDateToo()
    {
        var dbName = Guid.NewGuid().ToString();
        using var seedDb = CreateDb(dbName);
        foreach (var animeId in new[] { 1, 2 })
        {
            AddEntry(seedDb, animeId, WatchStatus.Watching, "finished_airing", 12, 12);
            AddRaise(seedDb, animeId, TwoDaysBefore, 11, 12);
        }
        await seedDb.SaveChangesAsync();
        var entries = await ReadUntrackedAsync(seedDb);
        using var db = CreateDb(dbName, new ScriptedConflictInterceptor(dbName, [new ConflictAttempt(1, WatchStatus.Watching, false)]));

        await CreateService(db).SettleAsync(entries, new Dictionary<int, int>());

        var records = await db.ActivityLogs.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
        Assert.Equal(["Episode 12"], records.Where(r => r.AnimeId == 1).Select(r => r.ChangeDetail));
        Assert.Equal(
            ["Episode 12", "Completed from Watching", "Finish date 2026-09-19"], records.Where(r => r.AnimeId == 2).Select(r => r.ChangeDetail));
    }

    // --- Re-open direction ---

    [Fact]
    public async Task ReopensAPartialCountCompletedEntryOnAnAiringAnime()
    {
        using var db = CreateDb();
        var finishDate = new DateOnly(2024, 1, 1);
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "currently_airing", TotalEpisodes = 24 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Completed, EpisodesWatched = 12, CompletedAt = finishDate,
        });
        await db.SaveChangesAsync();

        var syncScheduler = new RecordingEntrySyncScheduler();
        var service = CreateService(db, syncScheduler);

        var entries = await ReadUntrackedAsync(db);
        await service.SettleAsync(entries, new Dictionary<int, int> { [1] = 13 });

        Assert.Equal(WatchStatus.Watching, entries[0].Status);
        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(WatchStatus.Watching, stored.Status);
        Assert.Equal(12, stored.EpisodesWatched); // untouched
        Assert.Equal(finishDate, stored.CompletedAt); // untouched — never cleared automatically
        Assert.True(stored.PendingSync);
        Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
        Assert.Equal([1], syncScheduler.ScheduledAnimeIds);
    }

    [Fact]
    public async Task DoesNotReopenAnEntryThatHasWatchedTheTotalUnderAStaleCurrentlyAiringStatus()
    {
        // design.md D5: reads the total, not the aired count — a stale
        // currently_airing status must not repeatedly un-complete a run the
        // user has genuinely finished.
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "currently_airing", TotalEpisodes = 12 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Completed, EpisodesWatched = 12 });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var entries = await ReadUntrackedAsync(db);
        await service.SettleAsync(entries, new Dictionary<int, int> { [1] = 12 });

        Assert.Equal(WatchStatus.Completed, entries[0].Status);
        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(WatchStatus.Completed, stored.Status);
        Assert.Empty(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
    }

    [Fact]
    public async Task DoesNotTouchACompletedAtZeroEntryOnAFinishedAnime()
    {
        // design.md D5: the currently_airing guard is load-bearing — MAL
        // lists commonly hold entries imported as completed at a partial (or
        // zero) count on an already-finished show, and this must not churn them.
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Completed, EpisodesWatched = 0 });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var entries = await ReadUntrackedAsync(db);
        await service.SettleAsync(entries, new Dictionary<int, int>());

        Assert.Equal(WatchStatus.Completed, entries[0].Status);
        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(WatchStatus.Completed, stored.Status);
        Assert.Empty(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
    }

    [Fact]
    public async Task ReopeningIsIdempotent()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "currently_airing", TotalEpisodes = 24 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Anime = anime, Status = WatchStatus.Completed, EpisodesWatched = 12 });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var airedSoFar = new Dictionary<int, int> { [1] = 13 };

        await service.SettleAsync(await ReadUntrackedAsync(db), airedSoFar);
        await service.SettleAsync(await ReadUntrackedAsync(db), airedSoFar);

        Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
    }

    // --- Held entries (hold-startup-pending-sync-for-review design.md D15) ---

    [Fact]
    public async Task AnAutomaticReopenOnAHeldEntryLeavesTheHoldInPlace()
    {
        using var db = CreateDb();
        var heldAt = DateTimeOffset.UtcNow.AddDays(-1);
        var finishDate = new DateOnly(2024, 1, 1);
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "currently_airing", TotalEpisodes = 24 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Completed, EpisodesWatched = 12, CompletedAt = finishDate,
            PendingSync = true, HeldForReviewAt = heldAt,
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var entries = await ReadUntrackedAsync(db);
        await service.SettleAsync(entries, new Dictionary<int, int> { [1] = 13 });

        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(WatchStatus.Watching, stored.Status); // the automatic transition still applies
        Assert.Equal(heldAt, stored.HeldForReviewAt); // but the hold survives it
    }

    [Fact]
    public async Task AnAutomaticCompleteOnAHeldEntryLeavesTheHoldInPlace()
    {
        using var db = CreateDb();
        var heldAt = DateTimeOffset.UtcNow.AddDays(-1);
        var anime = new AnimeMetadata { Id = 1, Title = "Show", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 12,
            PendingSync = true, HeldForReviewAt = heldAt,
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var entries = await ReadUntrackedAsync(db);
        await service.SettleAsync(entries, new Dictionary<int, int>());

        var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 1);
        Assert.Equal(WatchStatus.Completed, stored.Status); // the automatic transition still applies
        Assert.Equal(heldAt, stored.HeldForReviewAt); // but the hold survives it
    }

    // --- Batched settle (design.md D5-D8): several entries move on one read
    // and one save, however many qualify, and a save that conflicts on one
    // entry drops only that entry. ---

    [Fact]
    public async Task SeveralCompletionsSettleInOneSave()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        AddEntry(db, 2, WatchStatus.Watching, "finished_airing", 24, 24);
        AddEntry(db, 3, WatchStatus.Watching, "finished_airing", 6, 6);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saveLog = new SaveLog(db);
        var syncScheduler = new RecordingEntrySyncScheduler(saveLog);
        var service = CreateService(db, syncScheduler);

        var entries = await ReadUntrackedAsync(db);
        await service.SettleAsync(entries, new Dictionary<int, int>());

        Assert.All(entries, e => Assert.Equal(WatchStatus.Completed, e.Status));
        foreach (var animeId in new[] { 1, 2, 3 })
        {
            var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == animeId);
            Assert.Equal(WatchStatus.Completed, stored.Status);
            Assert.NotNull(stored.CompletedAt);
            Assert.True(stored.PendingSync);
            Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == animeId).ToListAsync());
        }

        Assert.Equal(1, saveLog.Events.Count(e => e == "SavingChanges"));
        AssertTrackedBeforeFirstSave(saveLog, [1, 2, 3]);
        Assert.Equal(new[] { 1, 2, 3 }, syncScheduler.ScheduledAnimeIds.OrderBy(x => x));
    }

    [Fact]
    public async Task SeveralReopensSettleInOneSave()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Completed, "currently_airing", 24, 12);
        AddEntry(db, 2, WatchStatus.Completed, "currently_airing", 24, 10);
        AddEntry(db, 3, WatchStatus.Completed, "currently_airing", 24, 5);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saveLog = new SaveLog(db);
        var syncScheduler = new RecordingEntrySyncScheduler(saveLog);
        var service = CreateService(db, syncScheduler);

        var entries = await ReadUntrackedAsync(db);
        var airedSoFar = new Dictionary<int, int> { [1] = 13, [2] = 11, [3] = 6 };
        await service.SettleAsync(entries, airedSoFar);

        Assert.All(entries, e => Assert.Equal(WatchStatus.Watching, e.Status));
        foreach (var animeId in new[] { 1, 2, 3 })
        {
            var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == animeId);
            Assert.Equal(WatchStatus.Watching, stored.Status);
            Assert.True(stored.PendingSync);
            Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == animeId).ToListAsync());
        }

        Assert.Equal(1, saveLog.Events.Count(e => e == "SavingChanges"));
        AssertTrackedBeforeFirstSave(saveLog, [1, 2, 3]);
        Assert.Equal(new[] { 1, 2, 3 }, syncScheduler.ScheduledAnimeIds.OrderBy(x => x));
    }

    [Fact]
    public async Task AMixOfReopensAndCompletionsSettlesInOneSave()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Completed, "currently_airing", 24, 12); // reopen
        AddEntry(db, 2, WatchStatus.Watching, "finished_airing", 12, 12); // complete
        AddEntry(db, 3, WatchStatus.Completed, "currently_airing", 24, 10); // reopen
        AddEntry(db, 4, WatchStatus.Watching, "finished_airing", 6, 6); // complete
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saveLog = new SaveLog(db);
        var syncScheduler = new RecordingEntrySyncScheduler(saveLog);
        var service = CreateService(db, syncScheduler);

        var byId = (await ReadUntrackedAsync(db)).ToDictionary(e => e.AnimeId);
        // Caller order interleaves the two directions.
        var ordered = new[] { 1, 2, 3, 4 }.Select(id => byId[id]).ToList();
        var airedSoFar = new Dictionary<int, int> { [1] = 13, [3] = 11 };
        await service.SettleAsync(ordered, airedSoFar);

        Assert.Equal(WatchStatus.Watching, byId[1].Status);
        Assert.Equal(WatchStatus.Completed, byId[2].Status);
        Assert.Equal(WatchStatus.Watching, byId[3].Status);
        Assert.Equal(WatchStatus.Completed, byId[4].Status);

        foreach (var animeId in new[] { 1, 2, 3, 4 })
            Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == animeId).ToListAsync());

        Assert.Equal(1, saveLog.Events.Count(e => e == "SavingChanges"));
        AssertTrackedBeforeFirstSave(saveLog, [1, 2, 3, 4]);
        Assert.Equal(new[] { 1, 2, 3, 4 }, syncScheduler.ScheduledAnimeIds.OrderBy(x => x));
    }

    [Fact]
    public async Task NothingQualifiesTouchesNoDatabase()
    {
        using var db = CreateDb();

        var rewatchingAnime = new AnimeMetadata { Id = 1, Title = "Show 1", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        var rewatchingEntry = new UserAnimeEntry { AnimeId = 1, Anime = rewatchingAnime, Status = WatchStatus.Rewatching, EpisodesWatched = 12 };

        var finishedCompletedAnime = new AnimeMetadata { Id = 2, Title = "Show 2", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        var finishedCompletedEntry = new UserAnimeEntry { AnimeId = 2, Anime = finishedCompletedAnime, Status = WatchStatus.Completed, EpisodesWatched = 0 };

        var belowTotalAnime = new AnimeMetadata { Id = 3, Title = "Show 3", AiringStatus = "finished_airing", TotalEpisodes = 12 };
        var belowTotalEntry = new UserAnimeEntry { AnimeId = 3, Anime = belowTotalAnime, Status = WatchStatus.Watching, EpisodesWatched = 6 };

        var unknownTotalAnime = new AnimeMetadata { Id = 4, Title = "Show 4", AiringStatus = "currently_airing", TotalEpisodes = null };
        var unknownTotalEntry = new UserAnimeEntry { AnimeId = 4, Anime = unknownTotalAnime, Status = WatchStatus.Watching, EpisodesWatched = 12 };

        // Any database access from here on throws ObjectDisposedException, so
        // the assertion that nothing throws also proves pass 1 never touched it.
        db.Dispose();

        var syncScheduler = new RecordingEntrySyncScheduler();
        var service = CreateService(db, syncScheduler);

        await service.SettleAsync(
            [rewatchingEntry, finishedCompletedEntry, belowTotalEntry, unknownTotalEntry],
            new Dictionary<int, int>());

        Assert.Empty(syncScheduler.ScheduledAnimeIds);
    }

    [Fact]
    public async Task AnEntryMovedBeforeTheBatchedReadIsLeftAlone()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        AddEntry(db, 2, WatchStatus.Watching, "finished_airing", 12, 12);
        AddEntry(db, 3, WatchStatus.Watching, "finished_airing", 12, 12);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var entries = await ReadUntrackedAsync(db);

        // A change (an edit, a sync push) lands on anime 2 after the caller's
        // own untracked read but before settling's batched read.
        var moved = await db.UserAnimeEntries.SingleAsync(e => e.AnimeId == 2);
        moved.Status = WatchStatus.Dropped;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saveLog = new SaveLog(db);
        var syncScheduler = new RecordingEntrySyncScheduler(saveLog);
        var service = CreateService(db, syncScheduler);

        await service.SettleAsync(entries, new Dictionary<int, int>());

        Assert.Equal(WatchStatus.Completed, entries.Single(e => e.AnimeId == 1).Status);
        Assert.Equal(WatchStatus.Dropped, entries.Single(e => e.AnimeId == 2).Status);
        Assert.Equal(WatchStatus.Completed, entries.Single(e => e.AnimeId == 3).Status);

        var stored2 = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 2);
        Assert.Equal(WatchStatus.Dropped, stored2.Status);
        Assert.Empty(await db.ActivityLogs.Where(a => a.AnimeId == 2).ToListAsync());
        Assert.DoesNotContain(2, syncScheduler.ScheduledAnimeIds);

        foreach (var animeId in new[] { 1, 3 })
        {
            var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == animeId);
            Assert.Equal(WatchStatus.Completed, stored.Status);
            Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == animeId).ToListAsync());
        }

        Assert.Equal(1, saveLog.Events.Count(e => e == "SavingChanges"));
        Assert.Equal(new[] { 1, 3 }, syncScheduler.ScheduledAnimeIds.OrderBy(x => x));
    }

    [Fact]
    public async Task AConflictAtTheSaveDropsOnlyThatEntry()
    {
        var dbName = Guid.NewGuid().ToString();
        using var seedDb = CreateDb(dbName);
        AddEntry(seedDb, 1, WatchStatus.Watching, "finished_airing", 12, 12); // A
        AddEntry(seedDb, 2, WatchStatus.Watching, "finished_airing", 12, 12); // B
        AddEntry(seedDb, 3, WatchStatus.Watching, "finished_airing", 12, 12); // C
        await seedDb.SaveChangesAsync();
        var entries = await ReadUntrackedAsync(seedDb);

        // B's competing change stands in for a push landing between settle's
        // read and its save: it leaves B Watching with PendingSync cleared.
        var interceptor = new ScriptedConflictInterceptor(dbName, [new ConflictAttempt(2, WatchStatus.Watching, false)]);
        using var db = CreateDb(dbName, interceptor);
        var saveLog = new SaveLog(db);
        var syncScheduler = new RecordingEntrySyncScheduler(saveLog);
        var service = CreateService(db, syncScheduler);

        await service.SettleAsync(entries, new Dictionary<int, int>());

        Assert.Equal(WatchStatus.Completed, entries.Single(e => e.AnimeId == 1).Status);
        Assert.Equal(WatchStatus.Watching, entries.Single(e => e.AnimeId == 2).Status);
        Assert.Equal(WatchStatus.Completed, entries.Single(e => e.AnimeId == 3).Status);

        var storedB = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 2);
        Assert.Equal(WatchStatus.Watching, storedB.Status);
        Assert.Empty(await db.ActivityLogs.Where(a => a.AnimeId == 2).ToListAsync());
        Assert.DoesNotContain(2, syncScheduler.ScheduledAnimeIds);

        foreach (var animeId in new[] { 1, 3 })
        {
            var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == animeId);
            Assert.Equal(WatchStatus.Completed, stored.Status);
            Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == animeId).ToListAsync());
        }

        Assert.Equal(2, saveLog.Events.Count(e => e == "SavingChanges"));
        Assert.Equal(new[] { 1, 3 }, syncScheduler.ScheduledAnimeIds.OrderBy(x => x));
    }

    [Fact]
    public async Task TwoConflictsAcrossAttemptsLeaveOnlyTheThirdEntryMoved()
    {
        var dbName = Guid.NewGuid().ToString();
        using var seedDb = CreateDb(dbName);
        AddEntry(seedDb, 1, WatchStatus.Watching, "finished_airing", 12, 12); // A
        AddEntry(seedDb, 2, WatchStatus.Watching, "finished_airing", 12, 12); // B
        AddEntry(seedDb, 3, WatchStatus.Watching, "finished_airing", 12, 12); // C
        await seedDb.SaveChangesAsync();
        var entries = await ReadUntrackedAsync(seedDb);

        var interceptor = new ScriptedConflictInterceptor(dbName,
        [
            new ConflictAttempt(1, WatchStatus.Watching, false),
            new ConflictAttempt(2, WatchStatus.Watching, false),
        ]);
        using var db = CreateDb(dbName, interceptor);
        var saveLog = new SaveLog(db);
        var syncScheduler = new RecordingEntrySyncScheduler(saveLog);
        var service = CreateService(db, syncScheduler);

        await service.SettleAsync(entries, new Dictionary<int, int>());

        Assert.Equal(WatchStatus.Watching, entries.Single(e => e.AnimeId == 1).Status);
        Assert.Equal(WatchStatus.Watching, entries.Single(e => e.AnimeId == 2).Status);
        Assert.Equal(WatchStatus.Completed, entries.Single(e => e.AnimeId == 3).Status);

        foreach (var animeId in new[] { 1, 2 })
        {
            var stored = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == animeId);
            Assert.Equal(WatchStatus.Watching, stored.Status);
            Assert.Empty(await db.ActivityLogs.Where(a => a.AnimeId == animeId).ToListAsync());
            Assert.DoesNotContain(animeId, syncScheduler.ScheduledAnimeIds);
        }

        var storedC = await db.UserAnimeEntries.AsNoTracking().SingleAsync(e => e.AnimeId == 3);
        Assert.Equal(WatchStatus.Completed, storedC.Status);
        Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == 3).ToListAsync());
        Assert.Equal([3], syncScheduler.ScheduledAnimeIds);

        Assert.Equal(3, saveLog.Events.Count(e => e == "SavingChanges"));
    }

    [Fact]
    public async Task SyncsAreScheduledOnlyAfterTheFinalSaveInAPlainBatch()
    {
        using var db = CreateDb();
        AddEntry(db, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        AddEntry(db, 2, WatchStatus.Watching, "finished_airing", 12, 12);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saveLog = new SaveLog(db);
        var syncScheduler = new RecordingEntrySyncScheduler(saveLog);
        var service = CreateService(db, syncScheduler);

        await service.SettleAsync(await ReadUntrackedAsync(db), new Dictionary<int, int>());

        Assert.Equal(2, syncScheduler.ScheduledAnimeIds.Count);
        Assert.All(syncScheduler.CompletedSaveCountAtSchedule, c => Assert.Equal(saveLog.SavedChangesCount, c));
    }

    [Fact]
    public async Task SyncsAreScheduledOnlyAfterTheFinalSaveWithAConflict()
    {
        var dbName = Guid.NewGuid().ToString();
        using var seedDb = CreateDb(dbName);
        AddEntry(seedDb, 1, WatchStatus.Watching, "finished_airing", 12, 12);
        AddEntry(seedDb, 2, WatchStatus.Watching, "finished_airing", 12, 12);
        AddEntry(seedDb, 3, WatchStatus.Watching, "finished_airing", 12, 12);
        await seedDb.SaveChangesAsync();
        var entries = await ReadUntrackedAsync(seedDb);

        var interceptor = new ScriptedConflictInterceptor(dbName, [new ConflictAttempt(2, WatchStatus.Watching, false)]);
        using var db = CreateDb(dbName, interceptor);
        var saveLog = new SaveLog(db);
        var syncScheduler = new RecordingEntrySyncScheduler(saveLog);
        var service = CreateService(db, syncScheduler);

        await service.SettleAsync(entries, new Dictionary<int, int>());

        Assert.Equal(2, syncScheduler.ScheduledAnimeIds.Count);
        Assert.All(syncScheduler.CompletedSaveCountAtSchedule, c => Assert.Equal(saveLog.SavedChangesCount, c));
    }

    /// <summary>Every id in <paramref name="animeIds"/> was tracked from a
    /// query before the first save, and none was tracked after it — rules out
    /// a read, save, read, save shape hiding behind a single reported save
    /// count.</summary>
    private static void AssertTrackedBeforeFirstSave(SaveLog saveLog, IEnumerable<int> animeIds)
    {
        var events = saveLog.Events.ToList();
        var firstSaving = events.IndexOf("SavingChanges");
        Assert.True(firstSaving >= 0);
        foreach (var animeId in animeIds)
        {
            var tracked = events.IndexOf($"Tracked:{animeId}");
            Assert.True(tracked >= 0 && tracked < firstSaving);
        }
        Assert.DoesNotContain(events.Skip(firstSaving + 1), e => e.StartsWith("Tracked:"));
    }

    // Keeps no compiled query, so that LogQueries sees every one that runs and
    // not only the first of its kind.
    private static AnimeTrackerDbContext CreateDb(LogQueries queries) =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .UseMemoryCache(new MemoryCache(new MemoryCacheOptions { SizeLimit = 0 }))
            .AddInterceptors(queries)
            .Options);

    /// <summary>Counts the queries on the activity log.</summary>
    private sealed class LogQueries : IQueryExpressionInterceptor
    {
        public int Count { get; private set; }

        public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
        {
            if (new ExpressionPrinter().PrintExpression(queryExpression).Contains($"DbSet<{nameof(ActivityLog)}>"))
                Count++;
            return queryExpression;
        }
    }

    /// <summary>Records SavingChanges/SavedChanges and every entity tracked
    /// from a query, in occurrence order, so a test can assert the batched
    /// settle makes exactly one read before its save(s) rather than a read
    /// per entry (design.md D8's "Counting on InMemory").</summary>
    private sealed class SaveLog
    {
        private readonly List<string> _events = [];
        public IReadOnlyList<string> Events => _events;
        public int SavedChangesCount { get; private set; }

        public SaveLog(AnimeTrackerDbContext db)
        {
            db.ChangeTracker.Tracked += (_, e) =>
            {
                if (e.FromQuery && e.Entry.Entity is UserAnimeEntry entry)
                    _events.Add($"Tracked:{entry.AnimeId}");
            };
            db.SavingChanges += (_, _) => _events.Add("SavingChanges");
            db.SavedChanges += (_, _) =>
            {
                SavedChangesCount++;
                _events.Add("SavedChanges");
            };
        }
    }

    private sealed class RecordingEntrySyncScheduler(SaveLog? saveLog = null) : IEntrySyncScheduler
    {
        public List<int> ScheduledAnimeIds { get; } = [];
        public List<int> CompletedSaveCountAtSchedule { get; } = [];

        public void ScheduleSync(int animeId)
        {
            ScheduledAnimeIds.Add(animeId);
            if (saveLog is not null)
                CompletedSaveCountAtSchedule.Add(saveLog.SavedChangesCount);
        }
    }

    private sealed record ConflictAttempt(int? AnimeId, WatchStatus CompetingStatus, bool CompetingPendingSync);

    /// <summary>Simulates a Postgres concurrency conflict on InMemory, which
    /// neither bumps xmin nor rolls back a failed save, so a real conflict
    /// there would partly apply the batch. Writing the competing change
    /// through a second, independent DbContext and then throwing before
    /// anything is written mirrors what Postgres does: the whole transaction
    /// rolls back, and the competing writer's values are what a reload
    /// sees.</summary>
    private sealed class ScriptedConflictInterceptor(string databaseName, IReadOnlyList<ConflictAttempt> attempts) : SaveChangesInterceptor
    {
        private int _attemptIndex;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var attempt = _attemptIndex < attempts.Count ? attempts[_attemptIndex] : null;
            _attemptIndex++;
            if (attempt?.AnimeId is not { } animeId)
                return result;

            using var competing = CreateDb(databaseName);
            var competingEntry = await competing.UserAnimeEntries.SingleAsync(e => e.AnimeId == animeId, cancellationToken);
            competingEntry.Status = attempt.CompetingStatus;
            competingEntry.PendingSync = attempt.CompetingPendingSync;
            await competing.SaveChangesAsync(cancellationToken);

            var entry = eventData.Context!.ChangeTracker.Entries<UserAnimeEntry>().Single(e => e.Entity.AnimeId == animeId);
            // InternalEntityEntry is EF Core's own internal entry type; this
            // is the only public way to build a real IUpdateEntry for a
            // simulated DbUpdateConcurrencyException (design.md D8).
#pragma warning disable EF1001
            throw new DbUpdateConcurrencyException("simulated", [entry.GetInfrastructure()]);
#pragma warning restore EF1001
        }
    }
}
