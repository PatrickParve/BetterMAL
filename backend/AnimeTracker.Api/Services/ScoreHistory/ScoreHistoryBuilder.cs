using AnimeTracker.Api.Services.Series;

namespace AnimeTracker.Api.Services.ScoreHistory;

/// <summary>One stored score record, reduced to what the builder reads.</summary>
public readonly record struct ScoreRecordRow(DateTimeOffset DetectedAt, double Score);

/// <summary>One stored episode row, reduced to what the builder reads.</summary>
public record EpisodeRow(int Episode, DateTimeOffset AirsAtUtc);

/// <summary>One main-line entry as the series line sees it: who it is, when its
/// first and last episodes aired, whether the first is confirmed to have
/// (<paramref name="HasAired"/>), whether MyAnimeList reports it as airing now,
/// and its own points (<see cref="ScoreHistoryBuilder.BuildPoints"/>).</summary>
public record ScoreHistoryEntry(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    string? MediaType,
    DateOnly? AiredFrom,
    DateOnly? AiredTo,
    bool HasAired,
    bool CurrentlyAiring,
    IReadOnlyList<ScoreHistoryPointDto> Points);

/// <summary>Turns stored score records into the points an overlay draws, stored
/// episode rows into what aired between them, and a series' main-line entries
/// into its line (add-score-history-graph design.md D6, D7;
/// redesign-score-history design.md D2, D4, D6). Pure — no database, no clock — so
/// every case is a plain unit test, and the has-changed answer a page read gives
/// is the very one the overlay then draws, rather than a separate
/// <c>COUNT(DISTINCT)</c> that could disagree with it when a score moves and
/// returns within a day.</summary>
public static class ScoreHistoryBuilder
{
    /// <summary>The points of one anime: one per local calendar date, the last
    /// record of a date winning, and a point that repeats the one before it
    /// dropped. <paramref name="localDate"/> is the app's local day
    /// (<c>IBroadcastLocalTimeConverter.GetLocalDate</c>), so the dates match
    /// the rest of the app; a date-only value also means <c>dd.mm</c> could not
    /// tell two detections on one date apart anyway.</summary>
    public static List<ScoreHistoryPointDto> BuildPoints(
        IEnumerable<ScoreRecordRow> records, Func<DateTimeOffset, DateOnly> localDate)
    {
        var points = new List<ScoreHistoryPointDto>();
        var lastPerDate = records
            .OrderBy(r => r.DetectedAt)
            .GroupBy(r => localDate(r.DetectedAt))
            .Select(g => new ScoreHistoryPointDto(g.Key, g.Last().Score))
            .OrderBy(p => p.Date);

        foreach (var point in lastPerDate)
        {
            if (points.Count == 0 || points[^1].Score != point.Score)
                points.Add(point);
        }
        return points;
    }

    /// <summary>Whether the points hold at least two different scores. One
    /// record, or a score that moved and came back within a day, is no
    /// change.</summary>
    public static bool HasChanged(IReadOnlyList<ScoreHistoryPointDto> points) =>
        points.Select(p => p.Score).Distinct().Skip(1).Any();

    /// <summary>What aired during an anime's history, oldest first: one airing per
    /// local calendar date, from its lowest episode number to its highest
    /// (redesign-score-history design.md D2, D4).
    ///
    /// <list type="bullet">
    /// <item><description>It runs from the moment the first score was recorded to
    /// <paramref name="now"/>. An episode from before that has no score to stand
    /// at.</description></item>
    /// <item><description>Each airing carries the last score detected at or before
    /// the earliest of its episodes, whether or not it became the date's point:
    /// MyAnimeList's reaction to an episode comes after it, even on the same
    /// date.</description></item>
    /// </list></summary>
    public static List<ScoreHistoryAiringDto> BuildAirings(
        IEnumerable<EpisodeRow> episodes, IEnumerable<ScoreRecordRow> records, DateTimeOffset now, Func<DateTimeOffset, DateOnly> localDate)
    {
        var scores = records.OrderBy(r => r.DetectedAt).ToList();
        if (scores.Count == 0)
            return [];

        return episodes
            .Where(e => e.AirsAtUtc >= scores[0].DetectedAt && e.AirsAtUtc <= now)
            .GroupBy(e => localDate(e.AirsAtUtc))
            .OrderBy(day => day.Key)
            .Select(day =>
            {
                var earliest = day.Min(e => e.AirsAtUtc);
                return new ScoreHistoryAiringDto(
                    day.Key, day.Min(e => e.Episode), day.Max(e => e.Episode), scores.Last(r => r.DetectedAt <= earliest).Score);
            })
            .ToList();
    }

    /// <summary>Whether an anime's history could hold an episode, so that episode
    /// dates never fetched would be missing from it (redesign-score-history
    /// design.md D7). Not without a history, not for a movie or a one-episode
    /// anime, which is out before it has a score, and not when the anime is known
    /// to have finished before its first point.</summary>
    public static bool CouldHoldEpisodes(
        string? mediaType, int? totalEpisodes, DateOnly? airedTo, IReadOnlyList<ScoreHistoryPointDto> points) =>
        points.Count > 0
        && mediaType != "movie"
        && totalEpisodes != 1
        && !(airedTo < points[0].Date);

    /// <summary>A series' line: the unweighted mean of its main-line entries'
    /// scores over time, with a marker for each entry that came out while the
    /// line was recorded or was already on air when it began.
    ///
    /// <list type="bullet">
    /// <item><description><b>start</b> is the earliest first point of any
    /// entry. An entry with no points never counts.</description></item>
    /// <item><description>An entry <b>joins</b> on the earlier of its
    /// first-episode date and its first point, or on its first point when the
    /// date is unknown. One that had aired by the start counts from the
    /// start.</description></item>
    /// <item><description>On any date an entry's score is its latest point at
    /// or before that date or, before its first point, that first point. That
    /// carry-back is what keeps a late first record from reading as a change,
    /// and moves the line on a new season's first-episode date rather than the
    /// day its first score happened to be detected.</description></item>
    /// <item><description>The line has a point at the start, on each join after
    /// it, on every entry's later points and on each marked date, each the mean
    /// of the joined entries through <see cref="SeriesAverages.Mal"/> — the
    /// figure the series page's chip shows — rounded to two decimals, away from
    /// zero. A point repeating the one before it is dropped, unless its date is
    /// marked (a marker must sit on a real point).</description></item>
    /// <item><description>A marker carries the score the line held before its
    /// date, so a new season's own effect on the line comes after it. On the start
    /// there is nothing before, and it carries the score there.</description></item>
    /// </list></summary>
    public static ScoreHistoryDto BuildSeries(IReadOnlyList<ScoreHistoryEntry> mainLine, DateOnly today)
    {
        var counted = mainLine
            .Where(e => e.Points.Count > 0)
            .Select(e => new CountedEntry(e))
            .ToList();
        if (counted.Count == 0)
            return ScoreHistoryDto.Empty;

        var start = counted.Min(c => c.FirstDate);

        // Every date the line can move on. An entry that had aired by the start
        // counts from it.
        var events = new SortedSet<DateOnly> { start };
        foreach (var c in counted)
        {
            events.Add(c.JoinsOn < start ? start : c.JoinsOn);
            foreach (var point in c.Points)
                events.Add(point.Date);
        }

        // Marked dates can lie past the last of them: the line then runs on, level.
        var marked = mainLine
            .Select(e => (Entry: e, On: MarkedOn(e, start, today)))
            .Where(m => m.On is not null)
            .Select(m => (m.Entry, On: m.On!.Value))
            .OrderBy(m => m.On)
            .ToList();
        var markedDates = marked.Select(m => m.On).ToHashSet();

        var points = new List<ScoreHistoryPointDto>();
        foreach (var date in events.Union(markedDates).OrderBy(d => d))
        {
            var joined = counted.Where(c => c.JoinsOn <= date).Select(c => (double?)c.ScoreOn(date));
            if (SeriesAverages.Mal(joined).Value is not { } mean)
                continue; // nobody has joined yet: unreachable from the start on, but a mean of nothing is not a score

            var score = Math.Round(mean, 2, MidpointRounding.AwayFromZero);
            if (points.Count == 0 || points[^1].Score != score || markedDates.Contains(date))
                points.Add(new ScoreHistoryPointDto(date, score));
        }

        var markers = marked
            .Select(m => new ScoreHistoryMarkerDto(
                m.Entry.AnimeId, m.Entry.Title, m.Entry.EnglishTitle, m.Entry.PictureUrl, m.Entry.MediaType,
                m.Entry.AiredFrom!.Value, m.On, (points.LastOrDefault(p => p.Date < m.On) ?? points[0]).Score))
            .ToList();
        return new ScoreHistoryDto(points, [], markers, EpisodesPending: false);
    }

    /// <summary>The date an entry is marked on, or null when it isn't: its own
    /// first-episode date from <paramref name="start"/> on and, before that, the
    /// start itself if it hadn't finished by then (redesign-score-history design.md
    /// D6). An unknown last-episode date says nothing, so MyAnimeList reporting the
    /// entry as airing has to. MyAnimeList's dates are Japan's, so a season that
    /// airs there after midnight can have aired here while its date is still
    /// tomorrow's: it is marked once <paramref name="today"/> reaches it.</summary>
    private static DateOnly? MarkedOn(ScoreHistoryEntry entry, DateOnly start, DateOnly today)
    {
        if (!entry.HasAired || entry.AiredFrom is not { } aired || aired > today)
            return null;
        if (aired >= start)
            return aired;

        var stillOnAir = entry.AiredTo is { } ended ? ended >= start : entry.CurrentlyAiring;
        return stillOnAir ? start : null;
    }

    /// <summary>A main-line entry that has points, so counts toward the line:
    /// when it joins, and what it scored on any date.</summary>
    private sealed class CountedEntry(ScoreHistoryEntry entry)
    {
        public List<ScoreHistoryPointDto> Points { get; } = entry.Points.OrderBy(p => p.Date).ToList();

        public DateOnly FirstDate => Points[0].Date;

        /// <summary>The earlier of the first-episode date and the first point;
        /// the first point alone when the first-episode date is unknown.</summary>
        public DateOnly JoinsOn => entry.AiredFrom is { } aired && aired < FirstDate ? aired : FirstDate;

        /// <summary>The latest point at or before <paramref name="date"/> or,
        /// before the first point, that first point.</summary>
        public double ScoreOn(DateOnly date) => (Points.LastOrDefault(p => p.Date <= date) ?? Points[0]).Score;
    }
}
