using System.Text.Json.Serialization;

namespace AnimeTracker.Api.Services.Search;

/// <summary>One row in the type-ahead dropdown. Kind discriminates "anime"
/// (Id is the anime id) from "series" (Id is the series id, which is the
/// root entry's MAL id and so is itself the navigation target — key-series-
/// by-root-anime-id design.md D1/D7 — with EntryCount set) — design.md
/// decision 5 — and from "studio" (add-studio-pages design.md D9), whose
/// <see cref="Name"/> is the studio's name exactly as MyAnimeList credits it,
/// the studio page's key, with <see cref="AnimeCount"/> stored anime crediting
/// it; its Id is 0 and its Title the name.</summary>
public record AnimeSearchResultDto(
    string Kind, int Id, string Title, string? EnglishTitle, string? PictureUrl,
    int? EntryCount = null)
{
    // A studio row's own two fields, left off the wire for anime and series rows so
    // those rows read exactly as they did before studios were suggested.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AnimeCount { get; init; }

    public static AnimeSearchResultDto ForStudio(string name, int animeCount) =>
        new("studio", 0, name, null, null) { Name = name, AnimeCount = animeCount };

    public static AnimeSearchResultDto ForAnime(int id, string title, string? englishTitle, string? pictureUrl) =>
        new("anime", id, title, englishTitle, pictureUrl);

    public static AnimeSearchResultDto ForSeries(SeriesSearchResultDto series) =>
        new("series", series.SeriesId, series.Title, series.EnglishTitle, series.PictureUrl, series.EntryCount);
}
