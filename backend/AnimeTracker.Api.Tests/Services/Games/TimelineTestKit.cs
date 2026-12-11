using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Games;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Games.HigherOrLowerTestKit;

namespace AnimeTracker.Api.Tests.Services.Games;

// What the Timeline fixtures share (add-timeline-game sections 2-3): an eligible
// anime that started in a given month, the pool a deal draws on, the two kinds of
// stored franchise, and a game in progress written straight to the table. The
// database, the clock and the plain eligible anime are HigherOrLowerTestKit's.
internal static class TimelineTestKit
{
    /// <summary>An eligible anime that started in <paramref name="month"/> of
    /// <paramref name="year"/>, on the 15th unless a day is given. Equal weight to
    /// every other one by default: rank 100 is inside the full-weight band.</summary>
    public static AnimeMetadata Dated(
        int id, int year, int month, int day = 15, int? rank = 100, string? mediaType = "tv", string? rating = "pg_13") =>
        Anime(id, airedFrom: new DateOnly(year, month, day), rank: rank, mediaType: mediaType, rating: rating);

    /// <summary>Anime <paramref name="firstId"/> onwards, <paramref name="count"/> of
    /// them, each in a month of its own, one month apart from January 2001, in id
    /// order, so a lower id always aired earlier.</summary>
    public static async Task SeedMonthsAsync(AnimeTrackerDbContext db, int count, int firstId = 1)
    {
        for (var i = 0; i < count; i++)
        {
            var month = new DateOnly(2001, 1, 15).AddMonths(i);
            db.AnimeMetadata.Add(Dated(firstId + i, month.Year, month.Month));
        }

        await db.SaveChangesAsync();
    }

    /// <summary>The pool a deal draws on, as Start reads it.</summary>
    public static async Task<List<TimelineCandidate>> PoolAsync(AnimeTrackerDbContext db, GameSettings? settings = null) =>
        await TimelinePool.Query(db, settings ?? AnyAnime, Now).ToTimelineCandidates().ToListAsync();

    /// <summary>One related-anime row as MyAnimeList reports it: <paramref name="from"/>
    /// lists <paramref name="to"/>, and nothing is said the other way.</summary>
    public static AnimeRelatedAnime Relation(int from, int to, string type = "sequel") =>
        new() { AnimeId = from, RelatedAnimeId = to, RelationType = type, Title = $"Anime {to}" };

    /// <summary>A built series holding <paramref name="members"/>, with no
    /// related-anime row between them.</summary>
    public static async Task SameSeriesAsync(AnimeTrackerDbContext db, int seriesId, params int[] members)
    {
        db.Series.Add(new() { Id = seriesId, BuiltAt = Now });
        for (var i = 0; i < members.Length; i++)
        {
            db.SeriesMembers.Add(new SeriesMember
            {
                SeriesId = seriesId, AnimeId = members[i], IsMainLine = true, IsPrimary = true, Order = i,
            });
        }

        await db.SaveChangesAsync();
    }

    /// <summary>A game in progress, written straight to the table so a test can put
    /// any five in any order. The settings default to
    /// <see cref="HigherOrLowerTestKit.AnyAnime"/>.</summary>
    public static async Task<TimelineRun> AddTimelineRunAsync(
        AnimeTrackerDbContext db, int[] dealt, GameSettings? settings = null)
    {
        var s = settings ?? AnyAnime;
        var run = new TimelineRun
        {
            AnimeIds = [.. dealt],
            YearFrom = s.YearFrom, YearTo = s.YearTo, MediaTypes = s.MediaTypes, ListScope = s.List, HideHentai = s.HideHentai,
        };
        db.TimelineRuns.Add(run);
        await db.SaveChangesAsync();
        return run;
    }

    /// <summary>A context on the Npgsql provider with no server behind it: enough to
    /// turn a query into SQL, which proves it translates, and nothing more.</summary>
    public static AnimeTrackerDbContext NpgsqlDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseNpgsql("Host=localhost;Database=none").Options);
}
