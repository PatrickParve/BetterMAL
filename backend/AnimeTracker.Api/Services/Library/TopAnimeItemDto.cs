using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;

namespace AnimeTracker.Api.Services.Library;

/// <summary>One row of a Top anime list, MyAnimeList's or my own. Entry is null
/// when the anime isn't in my list yet — the row's action is "Add" in that case
/// and "Edit" otherwise, both driven by the same overlay via
/// Entry/TotalEpisodes.</summary>
public record TopAnimeItemDto(
    int Rank,
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    int? TotalEpisodes,
    double? MalScore,
    UserAnimeEntryDto? Entry,
    // gate-editing-on-aired-episodes: this page opens the entry editor, so it
    // needs the same aired-episode facts as CurrentlyWatchingItemDto to gate
    // the editor's own fields.
    string? AiringStatus,
    int? EpisodesAired,
    // The editor offers no Rank action for a music video, CM or PV
    // (list-editing), and my own list holds those too.
    string? MediaType)
{
    public static TopAnimeItemDto From(int rank, AnimeMetadata anime, UserAnimeEntry? entry, int? episodesAired) => new(
        rank,
        anime.Id,
        anime.Title,
        anime.EnglishTitle,
        anime.PictureUrl,
        anime.TotalEpisodes,
        anime.MalScore,
        entry is null ? null : UserAnimeEntryDto.FromEntity(entry),
        anime.AiringStatus,
        episodesAired,
        anime.MediaType);
}
