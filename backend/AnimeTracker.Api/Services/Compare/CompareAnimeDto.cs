namespace AnimeTracker.Api.Services.Compare;

/// <summary>One stored anime as the compare page shows it (add-list-comparison design.md D9):
/// what a card needs for an anime only the compared file holds, and what the entry editor
/// needs once it has been added. <c>PictureUrl</c> is the picture the app displays (a chosen
/// one where there is one). <c>EpisodesAired</c> is null when no aired episode is stored, and
/// <c>IsHentai</c> is true only for a stored <c>rx</c> rating, so an anime whose rating isn't
/// known counts as not hentai.
/// <para>The rest is what the page's stats read (add-compare-stats design.md D4).
/// <c>Genres</c> and <c>Studios</c> are the stored lists, empty where none are stored.
/// <c>AiredFrom</c> and <c>AverageEpisodeDurationSeconds</c> are null where unknown.
/// <c>HasDetails</c> is true when the anime has had a full-detail fetch or holds its genres:
/// it tells the page whether to fetch the anime for its stats.</para></summary>
public record CompareAnimeDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    string? PictureUrl,
    string? MediaType,
    int? TotalEpisodes,
    double? MalScore,
    string? AiringStatus,
    int? EpisodesAired,
    bool IsHentai,
    List<string> Genres,
    List<string> Studios,
    DateOnly? AiredFrom,
    int? AverageEpisodeDurationSeconds,
    bool HasDetails);

/// <summary>The lookup's answer: the stored anime among the ids asked for, and the ids with
/// no stored record at all. Both follow the order the ids were asked in, each id once.</summary>
public record CompareAnimeLookupDto(
    List<CompareAnimeDto> Items,
    List<int> MissingIds);
