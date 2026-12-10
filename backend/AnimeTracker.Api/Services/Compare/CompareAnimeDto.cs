namespace AnimeTracker.Api.Services.Compare;

/// <summary>One stored anime as the compare page shows it (add-list-comparison design.md D9):
/// what a card needs for an anime only the compared file holds, and what the entry editor
/// needs once it has been added. <c>PictureUrl</c> is the picture the app displays (a chosen
/// one where there is one). <c>EpisodesAired</c> is null when no aired episode is stored, and
/// <c>IsHentai</c> is true only for a stored <c>rx</c> rating, so an anime whose rating isn't
/// known counts as not hentai.</summary>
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
    bool IsHentai);

/// <summary>The lookup's answer: the stored anime among the ids asked for, and the ids with
/// no stored record at all. Both follow the order the ids were asked in, each id once.</summary>
public record CompareAnimeLookupDto(
    List<CompareAnimeDto> Items,
    List<int> MissingIds);
