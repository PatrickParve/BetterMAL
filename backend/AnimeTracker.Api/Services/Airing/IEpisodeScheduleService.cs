using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Airing;

/// <summary>An episode that airs on a particular local date: the local time of
/// day, its number, and the instant it airs (what the Airing page's grouping
/// orders and merges by).</summary>
public record ResolvedEpisode(TimeOnly LocalTime, int EpisodeNumber, DateTimeOffset AirsAtUtc);

/// <summary>Answers "does an episode of this anime air on this local date, and
/// which one?" — the single source of truth behind the home "Airing today"
/// list. A thin reader over stored per-episode AniList airing rows; never
/// estimates from a broadcast cadence.</summary>
public interface IEpisodeScheduleService
{
    Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default);

    /// <summary>The same local-date read as <see
    /// cref="ResolveOnLocalDateAsync(AnimeMetadata,DateOnly,CancellationToken)"/>,
    /// for many anime at once — but reporting every stored row on the date per
    /// anime, in air order, where the per-anime member reports only the
    /// earliest. The first row of an anime's list is exactly the per-anime
    /// answer. Default implementation loops over the per-anime member (a list
    /// of one), so a test double need not restate it — but any implementation
    /// backed by a database MUST override this with a single read (design.md
    /// D6), since the default still issues one query per anime.</summary>
    async Task<Dictionary<int, List<ResolvedEpisode>>> ResolveOnLocalDateAsync(IReadOnlyCollection<AnimeMetadata> anime, DateOnly localDate, CancellationToken ct = default)
    {
        var result = new Dictionary<int, List<ResolvedEpisode>>();
        foreach (var a in anime)
            if (await ResolveOnLocalDateAsync(a, localDate, ct) is { } episode)
                result[a.Id] = [episode];
        return result;
    }

    /// <summary>The earliest stored air instant after afterUtc, or null when no
    /// future episode is stored. Backs the currently-watching countdown.</summary>
    Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default);

    /// <summary>The same next-instant read as <see
    /// cref="NextAiringInstantAsync(AnimeMetadata,DateTimeOffset,CancellationToken)"/>,
    /// for many anime at once. Default implementation loops over the
    /// per-anime member, so a test double need not restate it — but any
    /// implementation backed by a database MUST override this with a single
    /// read (design.md D6), since the default still issues one query per
    /// anime.</summary>
    async Task<Dictionary<int, DateTimeOffset>> NextAiringInstantAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset afterUtc, CancellationToken ct = default)
    {
        var result = new Dictionary<int, DateTimeOffset>();
        foreach (var a in anime)
            if (await NextAiringInstantAsync(a, afterUtc, ct) is { } instant)
                result[a.Id] = instant;
        return result;
    }

    /// <summary>How many episodes have aired as of nowUtc: the highest stored
    /// episode number whose air instant has passed, or null when none has. An
    /// anime MyAnimeList reports as finished, with a known total, counts as
    /// fully aired instead: the total, or the stored figure where that is
    /// higher, however few episodes are stored. Reads the anime's
    /// AiringStatus and TotalEpisodes, so both must be loaded. Backs the home
    /// page's airing-progress bar, the detail page's aired count and the
    /// editing limit.</summary>
    Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>The same aired-so-far count as <see
    /// cref="EpisodesAiredAsOfAsync(AnimeMetadata,DateTimeOffset,CancellationToken)"/>,
    /// finished shows included, for many anime at once in a single database
    /// read. An anime with no stored aired row that doesn't count as fully
    /// aired is absent from the result.</summary>
    Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>The highest stored episode aired as of nowUtc for many anime,
    /// in a single database read, from ids alone. It can't see status or total,
    /// so unlike the two reads above it does not count a finished show as fully
    /// aired: a caller whose anime can include finished shows, and that uses
    /// the figure as a count, needs the <c>AnimeMetadata</c> overload. For
    /// airing shows (the series list's behind-count and the like), and for
    /// asking whether anything has aired.</summary>
    Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default);
}
