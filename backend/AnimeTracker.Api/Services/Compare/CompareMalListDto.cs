using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Compare;

/// <summary>One anime on a user's list, in the shape the page's own list-file reader gives a
/// file's entries (compare-with-a-mal-user design.md D2), so the page compares the two alike.
/// <c>Score</c> is null when the anime isn't scored.</summary>
public record CompareMalListEntryDto(
    int AnimeId,
    string Title,
    string? EnglishTitle,
    WatchStatus Status,
    int? Score,
    int EpisodesWatched,
    int RewatchCount);

public record CompareMalListDto(IReadOnlyList<CompareMalListEntryDto> Entries);
