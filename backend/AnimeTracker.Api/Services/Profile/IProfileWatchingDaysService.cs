namespace AnimeTracker.Api.Services.Profile;

public interface IProfileWatchingDaysService
{
    /// <summary>Every local calendar year that holds a watching day, oldest first, each
    /// with that year's watching days, top days and figures across my whole list, plus
    /// the anime those days name (taste-stats "A year's watching days across my whole
    /// list" and "The years the profile offers"). Built from stored data alone, so it
    /// asks nothing of MyAnimeList or AniList.</summary>
    Task<ProfileWatchingDaysDto> GetWatchingDaysAsync(CancellationToken ct = default);
}
