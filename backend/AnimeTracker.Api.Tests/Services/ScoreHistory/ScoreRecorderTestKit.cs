using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Airing.AniList;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.ScoreHistory;
using AnimeTracker.Api.Tests.Services.Airing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.ScoreHistory;

// The recorder every fixture that constructs a score-writing service needs
// (add-score-history-graph tasks 2.3/2.4): the real one over the same context,
// reading the real airing rows, so a fixture that seeds neither a score nor a
// status sees it do nothing at all.
internal static class ScoreRecorderTestKit
{
    public static AnimeScoreRecorder Create(AnimeTrackerDbContext db) =>
        new(db, new EpisodeScheduleService(new EpisodeAiringRepository(db), new BroadcastLocalTimeConverter()));
}

// The read service every fixture that constructs a page-read service needs
// (task 4.4): the real one over the same context, so a fixture that records no
// score sees every page report no history.
internal static class ScoreHistoryServiceTestKit
{
    public static ScoreHistoryService Create(AnimeTrackerDbContext db)
    {
        var localTime = new BroadcastLocalTimeConverter();
        return new ScoreHistoryService(db, localTime, new EpisodeScheduleService(new EpisodeAiringRepository(db), localTime));
    }
}

// The fetch of a history's missing episode dates (redesign-score-history task 2.1):
// the real history reads and the real airing refresh over one context, as one
// request has them, with AniList scripted. Give calls that overlap the same gate.
internal static class ScoreHistoryRefreshTestKit
{
    public static ScoreHistoryRefreshService Create(
        AnimeTrackerDbContext db, IAniListClient aniList, RefreshGate? gate = null, ILogger<ScoreHistoryRefreshService>? logger = null,
        TimeSpan? fetchLimit = null) =>
        new(ScoreHistoryServiceTestKit.Create(db), AiringRefreshTestKit.CreateService(db, aniList), gate ?? new RefreshGate(),
            logger ?? NullLogger<ScoreHistoryRefreshService>.Instance, fetchLimit);
}
