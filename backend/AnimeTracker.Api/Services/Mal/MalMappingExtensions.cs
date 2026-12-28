using System.Globalization;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Mal.Dto;

namespace AnimeTracker.Api.Services.Mal;

/// <summary>Maps MAL's wire vocabulary (snake_case status strings, partial
/// "yyyy"/"yyyy-MM"/"yyyy-MM-dd" dates, "HH:mm" broadcast times) to domain
/// types. Kept separate from MalClient/MalAnimeNode, which deliberately stay
/// close to the raw wire format.</summary>
public static class MalMappingExtensions
{
    /// <summary>The one switch over MAL's known list-status strings. A new MAL
    /// status is added here alone — <see cref="ToWatchStatus"/> and <see
    /// cref="HasRecognizedStatus"/> both go through this.</summary>
    public static bool TryToWatchStatus(this string malStatus, out WatchStatus status)
    {
        switch (malStatus)
        {
            case "watching": status = WatchStatus.Watching; return true;
            case "completed": status = WatchStatus.Completed; return true;
            case "on_hold": status = WatchStatus.OnHold; return true;
            case "dropped": status = WatchStatus.Dropped; return true;
            case "plan_to_watch": status = WatchStatus.PlanToWatch; return true;
            default: status = default; return false;
        }
    }

    public static WatchStatus ToWatchStatus(this string malStatus) =>
        malStatus.TryToWatchStatus(out var status)
            ? status
            : throw new ArgumentOutOfRangeException(nameof(malStatus), malStatus, "Unrecognized MAL list status.");

    /// <summary>True when a MAL list status is either absent (the existing
    /// Plan-to-watch default) or one of the known strings <see
    /// cref="TryToWatchStatus"/> maps.</summary>
    public static bool HasRecognizedStatus(this MalListStatus? status) =>
        status?.Status is null || status.Status.TryToWatchStatus(out _);

    public static string ToMalStatusString(this WatchStatus status) => status switch
    {
        WatchStatus.Watching => "watching",
        WatchStatus.Completed => "completed",
        WatchStatus.OnHold => "on_hold",
        WatchStatus.Dropped => "dropped",
        WatchStatus.PlanToWatch => "plan_to_watch",
        // mal-write-sync: MAL has no rewatching status, so a rewatch is
        // pushed as a normal in-progress watch (design.md D4) — reconciliation
        // is taught not to read that back as a demotion (see ReconciliationService).
        WatchStatus.Rewatching => "watching",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    /// <summary>MAL returns partial dates ("2024", "2024-01", "2024-01-15") for
    /// aired-from/to and full dates for list start/finish dates. Unparseable or
    /// empty input maps to null rather than throwing.</summary>
    public static DateOnly? ParseMalDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        if (DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var full))
            return full;
        if (DateOnly.TryParseExact(raw, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var yearMonth))
            return yearMonth;
        if (DateOnly.TryParseExact(raw, "yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var year))
            return year;
        return null;
    }

    public static TimeOnly? ParseMalTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        return TimeOnly.TryParseExact(raw, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : null;
    }

    /// <summary>MAL broadcast day-of-week. The official MAL v2 API returns the
    /// singular lowercase form ("monday"); the unofficial Jikan API returns the
    /// plural ("Mondays"). TrimEnd('s') normalizes both so either source works.
    /// Unrecognized or empty input maps to null rather than throwing.</summary>
    public static DayOfWeek? ParseMalDayOfWeek(string? raw) => raw?.Trim().ToLowerInvariant().TrimEnd('s') switch
    {
        "sunday" => DayOfWeek.Sunday,
        "monday" => DayOfWeek.Monday,
        "tuesday" => DayOfWeek.Tuesday,
        "wednesday" => DayOfWeek.Wednesday,
        "thursday" => DayOfWeek.Thursday,
        "friday" => DayOfWeek.Friday,
        "saturday" => DayOfWeek.Saturday,
        _ => null,
    };

    /// <summary>Every studio MAL credits the node with, in MAL's order, skipping
    /// blank names. Null when the node carries no studios field at all; empty
    /// when MAL credits none.</summary>
    private static List<MalStudio>? CreditedStudios(this MalAnimeNode node) => node.Studios?
        .Where(studio => !string.IsNullOrWhiteSpace(studio.Name))
        .ToList();

    /// <summary>Writes the studios' names and their MyAnimeList ids together, from one
    /// filtered list, so the two lists always line up (add-studio-pages design.md D11):
    /// a blank name drops its id with it. The one writer of both columns.</summary>
    private static void WriteStudiosTo(this List<MalStudio>? studios, AnimeMetadata target)
    {
        target.Studios = studios?.Select(studio => studio.Name).ToList();
        target.MalStudioIds = studios?.Select(studio => studio.Id).ToList();
    }

    /// <summary>Builds a new cached metadata row from a MAL anime node.</summary>
    public static AnimeMetadata ToAnimeMetadata(this MalAnimeNode node, DateTimeOffset now)
    {
        var metadata = new AnimeMetadata { Id = node.Id, Title = node.Title };
        node.ApplyTo(metadata, now);
        return metadata;
    }

    /// <summary>Copies a MAL anime node's fields onto an existing cached row —
    /// the update-in-place counterpart of <see cref="ToAnimeMetadata"/>, so
    /// on-demand refresh, reconciliation, and import all share one mapping.
    /// Full/rich upsert: also overwrites detail-page fields (genres, synopsis,
    /// background, related anime), so only call this from a full-detail fetch
    /// — never from a lean listing refresh (see <see cref="ApplyLeanTo"/>).</summary>
    public static void ApplyTo(this MalAnimeNode node, AnimeMetadata target, DateTimeOffset now)
    {
        target.Title = node.Title;
        target.EnglishTitle = string.IsNullOrWhiteSpace(node.AlternativeTitles?.En) ? null : node.AlternativeTitles.En;

        // No ordering hazard, no guard — SelectedPictureUrl is untouched
        // here, so re-deriving is always safe, the same obligation
        // MalTotalEpisodes/ResolveTotalEpisodes already carries below.
        target.MalPictureUrl = node.MainPicture?.Large ?? node.MainPicture?.Medium;
        target.ResolvePictureUrl();

        node.ApplyPictureSetTo(target, now);

        target.MalScore = node.Mean;
        target.MediaType = node.MediaType;
        target.AiringStatus = node.Status;
        target.Rating = node.Rating;
        target.MalTotalEpisodes = node.NumEpisodes is null or 0 ? null : node.NumEpisodes;
        target.ResolveTotalEpisodes();
        target.AiredFrom = ParseMalDate(node.StartDate);
        target.AiredTo = ParseMalDate(node.EndDate);
        node.CreditedStudios().WriteStudiosTo(target);
        target.BroadcastDayOfWeek = node.Broadcast?.DayOfTheWeek;
        target.BroadcastTime = ParseMalTime(node.Broadcast?.StartTime);
        target.PopularityRank = node.Popularity;
        target.Rank = node.Rank;
        target.Genres = node.Genres?.Select(g => g.Name).ToList();
        target.Synopsis = node.Synopsis;
        target.Background = node.Background;
        target.AverageEpisodeDurationSeconds = node.AverageEpisodeDuration;
        target.Source = node.Source;

        target.RelatedAnime = node.RelatedAnime?
            .Where(edge => edge.Node is not null)
            .Select((edge, index) => new AnimeRelatedAnime
            {
                AnimeId = target.Id,
                RelatedAnimeId = edge.Node.Id,
                RelationType = edge.RelationType ?? "",
                Title = edge.Node.Title,
                PictureUrl = edge.Node.MainPicture?.Large ?? edge.Node.MainPicture?.Medium,
                MediaType = edge.Node.MediaType,
                SortOrder = index,
            })
            .ToList() ?? [];

        target.LastSyncedAt = now;
        target.LastScoreSyncedAt = now;
        target.LastRefreshFailedAt = null;
    }

    /// <summary>Writes the picture set only when <paramref name="node"/> asked
    /// for `pictures` — an omitted field must not clear a stored set (spec
    /// `mal-api-integration` "An omitted field does not clear a stored set").
    /// Shared by <see cref="ApplyTo"/> and the single-anime picture backfill
    /// (Services/Artwork/PictureRefreshService), which fetches with only this
    /// field and must not touch anything else on the row.</summary>
    public static void ApplyPictureSetTo(this MalAnimeNode node, AnimeMetadata target, DateTimeOffset now)
    {
        if (node.Pictures is null) return;

        target.PictureUrls = node.Pictures
            .Select(p => p.Large ?? p.Medium)
            .Where(url => url is not null)
            .Select(url => url!)
            .ToList();
        target.PicturesSyncedAt = now;
    }

    /// <summary>Builds a new cached metadata row from a lean listing node
    /// (Season/Top-Anime browsing), with the studios the node carries; a node
    /// without the field leaves them null (see <see cref="ApplyLeanTo"/>).</summary>
    public static AnimeMetadata ToLeanAnimeMetadata(this MalAnimeNode node, DateTimeOffset now)
    {
        var metadata = new AnimeMetadata { Id = node.Id, Title = node.Title };
        node.ApplyLeanTo(metadata, now);
        return metadata;
    }

    /// <summary>Builds a basic cached row from a node of setup's list read
    /// (<see cref="MalClient.SetupListFields"/>): the lean fields, plus airing status, dates,
    /// broadcast, studios, genres, synopsis, episode duration and source. It has no relations
    /// and no picture set, and leaves <see cref="AnimeMetadata.LastSyncedAt"/> at its default,
    /// so the row still counts as never fully fetched and setup's details step takes it.</summary>
    public static AnimeMetadata ToBasicAnimeMetadata(this MalAnimeNode node, DateTimeOffset now)
    {
        var metadata = node.ToLeanAnimeMetadata(now);
        metadata.AiringStatus = node.Status;
        metadata.AiredFrom = ParseMalDate(node.StartDate);
        metadata.AiredTo = ParseMalDate(node.EndDate);
        node.CreditedStudios().WriteStudiosTo(metadata);
        metadata.BroadcastDayOfWeek = node.Broadcast?.DayOfTheWeek;
        metadata.BroadcastTime = ParseMalTime(node.Broadcast?.StartTime);
        metadata.Genres = node.Genres?.Select(g => g.Name).ToList();
        metadata.Synopsis = node.Synopsis;
        metadata.AverageEpisodeDurationSeconds = node.AverageEpisodeDuration;
        metadata.Source = node.Source;
        return metadata;
    }

    /// <summary>Lean upsert: writes only listing-page fields (title, picture,
    /// episode count, type, score, rank/popularity) and the studios, and never
    /// touches rich detail-page fields (airing status/dates, broadcast, genres,
    /// synopsis, background, related anime) or <see cref="AnimeMetadata.LastSyncedAt"/> —
    /// so a Season/Top-Anime browse can never clobber richer data a full
    /// detail fetch already populated on the same row. `Rating` is written here
    /// too — it's in both the lean and full field sets, so this always has a
    /// real value rather than clobbering one with null.
    ///
    /// <para>Studios, with their MyAnimeList ids, are written whenever the node
    /// carries the field, which every listing asks for (add-studio-pages design.md
    /// D2, D11): the list is the one a full fetch writes, from the same MyAnimeList
    /// data, so it never replaces better data with worse. A node without the field
    /// changes neither, so an answer that didn't ask for studios leaves the stored
    /// ones alone.</para></summary>
    public static void ApplyLeanTo(this MalAnimeNode node, AnimeMetadata target, DateTimeOffset now)
    {
        target.Title = node.Title;
        target.EnglishTitle = string.IsNullOrWhiteSpace(node.AlternativeTitles?.En) ? null : node.AlternativeTitles.En;

        // Same re-derive as ApplyTo, no guard needed — SelectedPictureUrl is
        // untouched here. Lean nodes never carry `pictures`, so
        // PictureUrls/PicturesSyncedAt are untouched here too.
        target.MalPictureUrl = node.MainPicture?.Large ?? node.MainPicture?.Medium;
        target.ResolvePictureUrl();

        target.MalScore = node.Mean;
        target.MediaType = node.MediaType;
        target.Rating = node.Rating;
        target.MalTotalEpisodes = node.NumEpisodes is null or 0 ? null : node.NumEpisodes;
        target.ResolveTotalEpisodes();
        target.PopularityRank = node.Popularity;
        target.Rank = node.Rank;
        node.ApplyStudiosTo(target);
        target.LastScoreSyncedAt = now;
    }

    /// <summary>Writes the studios the node carries, with their MyAnimeList ids, as a listing
    /// writes them: when the node has no studios field, nothing changes. Shared by
    /// <see cref="ApplyLeanTo"/> and the read a studio's MyAnimeList link makes of one anime
    /// (<see cref="AnimeTracker.Api.Services.Studios.MalStudioLinkResolver"/>), which must
    /// touch nothing else on the row.</summary>
    public static void ApplyStudiosTo(this MalAnimeNode node, AnimeMetadata target)
    {
        if (node.Studios is not null)
            node.CreditedStudios().WriteStudiosTo(target);
    }

    /// <summary>What the compare page's store adds to an anime's record (add-compare-stats
    /// design.md D5), from a node read with <see cref="IMalCompareClient"/>'s anime fields, on its
    /// own or as part of a user's list (<see cref="IMalPublicListClient"/>):
    /// <list type="bullet">
    /// <item>Genres and studios (with the studios' MyAnimeList ids), written as a full fetch
    /// writes them, but as empty lists when the node holds none. A stored list, even an empty one, is what marks the anime as
    /// fetched for its details, so it is never fetched for them again.</item>
    /// <item>The episode length and premiere date, only where the record has none.</item>
    /// </list>
    /// Nothing else: titles, picture, scores, episode count, rating and every sync timestamp
    /// stay as stored, so the anime still counts as never fully fetched.</summary>
    public static void ApplyCompareDetailsTo(this MalAnimeNode node, AnimeMetadata target)
    {
        target.Genres = node.Genres?.Select(g => g.Name).ToList() ?? [];
        (node.CreditedStudios() ?? []).WriteStudiosTo(target);
        target.AverageEpisodeDurationSeconds ??= node.AverageEpisodeDuration;
        target.AiredFrom ??= ParseMalDate(node.StartDate);
    }

    /// <summary>Builds a user-list entry from MAL's list-status shape (e.g. from
    /// import or reconciliation) — always PendingSync=false since the data came
    /// from MAL and there is nothing to push back.</summary>
    /// <param name="local">The entry the anime has here, or null when it isn't on my
    /// list here, as for an entry about to be stored.</param>
    /// <param name="airedInFull">From <see cref="MalAiredInFull"/>. It decides, with
    /// <paramref name="local"/>, how MAL's `watching` is read
    /// (<see cref="MalStatusResolution.Resolve"/>).</param>
    public static UserAnimeEntry ToUserAnimeEntry(int animeId, MalListStatus? status, UserAnimeEntry? local, bool airedInFull, DateTimeOffset now)
    {
        var entry = new UserAnimeEntry { AnimeId = animeId, PendingSync = false };
        status.WriteTo(entry, local, airedInFull, now);
        return entry;
    }

    /// <summary>Copies MAL list-status fields onto an existing user-list entry —
    /// the update-in-place counterpart of <see cref="ToUserAnimeEntry"/>, so an
    /// already-existing entry can be refreshed the same way import builds a new
    /// one, as when a held change is declined
    /// (<see cref="AnimeTracker.Api.Services.Sync.HeldChangeService"/>). Does not
    /// touch PendingSync — callers guard that, and clear it only after this, which
    /// reads it.
    /// Resolves the incoming status against the entry as it is before this
    /// (design.md D1) so a local Rewatching entry survives. Never for an entry
    /// just created, whose status says nothing yet.</summary>
    public static void ApplyTo(this MalListStatus? status, UserAnimeEntry target, bool airedInFull, DateTimeOffset now) =>
        status.WriteTo(target, target, airedInFull, now);

    private static void WriteTo(this MalListStatus? status, UserAnimeEntry target, UserAnimeEntry? local, bool airedInFull, DateTimeOffset now)
    {
        var remoteStatus = status?.Status?.ToWatchStatus() ?? WatchStatus.PlanToWatch;
        var finishDate = ParseMalDate(status?.FinishDate);

        // Before anything else is written: `local` may be the target itself.
        target.Status = MalStatusResolution.Resolve(local, remoteStatus, finishDate, airedInFull);
        target.EpisodesWatched = status?.NumEpisodesWatched ?? 0;
        target.MyScore = status?.Score is null or 0 ? null : status.Score;
        target.StartedAt = ParseMalDate(status?.StartDate);
        target.CompletedAt = finishDate;
        target.RewatchCount = status?.NumTimesRewatched ?? 0;
        target.LastSyncedAt = now;
    }
}
