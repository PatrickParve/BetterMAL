using AnimeTracker.Api.Services.Taste;

namespace AnimeTracker.Api.Services.Profile;

public interface IProfileService
{
    Task<ProfileDto> GetProfileAsync(CancellationToken ct = default);

    /// <summary>The full edit history, most recent first, each row carrying the ids of
    /// the log records it stands for.</summary>
    Task<List<ActivityHistoryItemDto>> GetActivityHistoryAsync(CancellationToken ct = default);

    /// <summary>The Latest updates feed alone, as <see cref="GetProfileAsync"/> embeds
    /// it, for a deletion's answer (delete-edit-history-logs design D4).</summary>
    Task<List<ActivityFeedItemDto>> GetRecentActivityAsync(CancellationToken ct = default);

    /// <summary>The "My top anime" section for one scope (all or one media
    /// type), computed from the same ranking rules as the section embedded in
    /// <see cref="GetProfileAsync"/>.</summary>
    Task<TopAnimeSectionDto> GetTopAnimeSectionAsync(string mediaType, CancellationToken ct = default);

    /// <summary>The "Most rewatched" section for one scope (all or one media
    /// type), computed from the same ranking rules as the section embedded in
    /// <see cref="GetProfileAsync"/>.</summary>
    Task<RewatchedSectionDto> GetRewatchedSectionAsync(string mediaType, CancellationToken ct = default);

    /// <summary>The "Top series" section: every franchise with a member in my
    /// list, each carrying both main-series averages computed the same way
    /// the series page computes them (design.md decision 1/2), pre-ordered by
    /// my average descending. Also schedules background builds for a bounded
    /// batch of my-list anime that belong to no stored series yet (design.md
    /// decision 6), so the ranking's coverage grows a little on every
    /// read.</summary>
    Task<TopSeriesSectionDto> GetTopSeriesSectionAsync(CancellationToken ct = default);

    /// <summary>"Most rewatched"'s Series scope: every franchise with
    /// above-zero total rewatch time, summed across every member — main line
    /// and extras alike — using the same per-entry arithmetic <c>WatchMath</c>
    /// uses for the profile's own rewatch-inclusive stats (design.md
    /// D8/D9), so a franchise total and those stats can never disagree.
    /// Deliberately does not schedule background series builds itself — the
    /// same profile page's Top series read already does that (design.md
    /// D10), and queueing the same ids twice only contends on one
    /// queue.</summary>
    Task<RewatchedSeriesSectionDto> GetRewatchedSeriesSectionAsync(CancellationToken ct = default);

    /// <summary>"Most time spent": every franchise with above-zero total
    /// watch time — first viewings plus rewatches, summed across every
    /// member, main line and extras alike — using the same per-entry
    /// arithmetic <c>WatchMath</c> uses for the profile's own <c>Days</c>
    /// stat (add-time-spent-and-trim-empty-scopes design.md D7/D8), so a
    /// franchise total and that stat can never disagree. Deliberately does
    /// not schedule background series builds itself, for the same reason as
    /// <see cref="GetRewatchedSeriesSectionAsync"/> (design.md D6).</summary>
    Task<TimeSpentSeriesSectionDto> GetTimeSpentSeriesSectionAsync(CancellationToken ct = default);

    /// <summary>Everything the profile's genre and studio sections draw (taste-stats
    /// design.md D1/D9): Hidden gems, Top genres and Top studios in both orders,
    /// Favourite combos, and the demographic, source and era splits. Counted over every
    /// entry except Plan to watch, built from stored data alone, so it asks nothing
    /// of MyAnimeList or AniList. A separate read, so the profile's first paint does
    /// not wait on it.</summary>
    Task<TasteSectionDto> GetTasteSectionAsync(CancellationToken ct = default);
}
