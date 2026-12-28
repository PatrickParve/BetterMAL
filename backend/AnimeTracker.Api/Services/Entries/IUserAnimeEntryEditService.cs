namespace AnimeTracker.Api.Services.Entries;

public interface IUserAnimeEntryEditService
{
    Task<UserAnimeEntryDto> UpdateEntryAsync(int animeId, UserAnimeEntryEditRequest request, CancellationToken ct = default);

    /// <summary>What raising this entry's count would make it, as far as only the server can
    /// tell (<see cref="RewatchCheck"/>). Writes nothing. Throws AnimeNotFoundException or
    /// EntryNotFoundException if there is no such anime or it isn't in my list.</summary>
    Task<EntryResumeDto> GetResumeAsync(int animeId, CancellationToken ct = default);

    /// <summary>Removes the anime from my list: deletes the UserAnimeEntry,
    /// logs the removal, and queues its durable MAL removal. Throws
    /// EntryNotFoundException if the anime isn't in my list.</summary>
    Task RemoveEntryAsync(int animeId, CancellationToken ct = default);
}
