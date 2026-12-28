using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Entries;

public class AnimeNotFoundException(int animeId) : Exception($"Anime {animeId} was not found.");

// polish-detail-dates-and-error-messages design.md D8: the one base class
// every entry-edit rejection derives from, so EntriesController can collapse
// its per-type catches into one BadRequest(ex.Message) — these messages are
// read by a person, so none of them may name an id, a parameter, or a type.
public class EntryEditRejectedException(string message) : Exception(message);

public class CannotCompleteUnknownEpisodeCountException(int animeId)
    : EntryEditRejectedException("This anime's total episode count is unknown, so it can't be marked Completed.");

public class EntryNotFoundException(int animeId) : Exception("This anime isn't in my list.");

public class RewatchingNotEligibleException(int animeId, string reason)
    : EntryEditRejectedException($"This anime can't be set to Rewatching: {reason}.");

// fix-log-records-rewatches-and-undo design D8: an anime that has aired in full
// and that I finished once can only be watched again.
public class WatchingNotPossibleWithFinishDateException(int animeId)
    : EntryEditRejectedException(
        "This anime has a finish date, so it can't be set to Watching. Choose Rewatching, or clear the finish date.");

// fix-log-records-rewatches-and-undo design D10: not a rejection. The edit takes a rewatch to
// its last episode in a rush, so it has to come again with the answer
// (UserAnimeEntryEditRequest.RewatchFinished). Until then none of it is saved.
public class RewatchFinishedQuestionException(int rewatchCount, DateTimeOffset askedAt)
    : Exception("Say first whether you finished this rewatch.")
{
    public int RewatchCount { get; } = rewatchCount;
    public DateTimeOffset AskedAt { get; } = askedAt;
}

// gate-editing-on-aired-episodes: rejections for edits that would record
// having watched, rated, or settled an anime that has aired no episode
// (design.md D1/D5).

public class EpisodesWatchedRequiresAiredEpisodeException(int animeId)
    : EntryEditRejectedException("No episode of this anime has aired yet, so episodes watched can't be set above 0.");

public class StatusRequiresAiredEpisodeException(int animeId, WatchStatus status)
    : EntryEditRejectedException($"No episode of this anime has aired yet, so status can't be set to {status}.");

public class ScoreRequiresAiredEpisodeException(int animeId)
    : EntryEditRejectedException("No episode of this anime has aired yet, so a score can't be set.");

public class RewatchCountRequiresAiredEpisodeException(int animeId)
    : EntryEditRejectedException("No episode of this anime has aired yet, so rewatch count can't be set above 0.");

// refine-sync-status-and-episode-totals design.md D4: Completed means every
// episode of the total has aired and been watched, decided by
// AiredEpisodeGate.EverythingHasAired rather than MAL's own (routinely
// stale) airing status — this is what's rejected when the run isn't fully
// out yet, replacing the old currently-airing-only aired-count rejection.
public class CannotCompleteBeforeFullyAiredException(int animeId)
    : EntryEditRejectedException("This anime hasn't aired in full yet, so it can't be marked Completed.");
