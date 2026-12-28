namespace AnimeTracker.Api.Services.Entries;

using System.Text.Json.Serialization;
using AnimeTracker.Api.Models;

/// <summary>Partial edit — only set fields are applied. Mirrors
/// MalListStatusUpdate's "only what changed" shape on the inbound side.
///
/// StartedAt/CompletedAt need to distinguish a third state a plain nullable
/// can't express: "absent" (field not being edited) from "present as null"
/// (clear the date) — unlike every other field here, where null already means
/// "not being edited". The HasStartedAt/HasCompletedAt flags are flipped by
/// the property setters below, and System.Text.Json only invokes a property's
/// setter for keys actually present in the request body, so a JSON body that
/// omits the key entirely leaves the flag false.
///
/// HasStatus exists for the same reason: the resume-to-Watching rule
/// (polish-more-progress-and-overlays design.md D5) needs to tell "status
/// sent, and equal to the stored one" from "status not sent at all", which
/// Status alone can't express since both cases leave it equal to the stored
/// value.</summary>
public class UserAnimeEntryEditRequest
{
    private WatchStatus? _status;
    public WatchStatus? Status
    {
        get => _status;
        set { _status = value; HasStatus = true; }
    }

    [JsonIgnore]
    public bool HasStatus { get; private set; }

    public int? EpisodesWatched { get; set; }
    public int? MyScore { get; set; }
    public int? RewatchCount { get; set; }

    /// <summary>The answer to "Did you finish this rewatch?", in the edit that was asked about
    /// (<see cref="RewatchFinishedQuestionException"/>), sent again. Only an edit that ends a
    /// rewatch goes by it (fix-log-records-rewatches-and-undo design D10).</summary>
    public bool? RewatchFinished { get; set; }

    /// <summary>When that was asked, as the question gave it. The quick raises that a No takes
    /// back go up to then, however long the answer took.</summary>
    public DateTimeOffset? AskedAt { get; set; }

    /// <summary>Sent as true by the completion score prompt alone: MyScore is then
    /// logged even when the anime already has that score, so the log shows that I
    /// pressed Save (fix-log-records-rewatches-and-undo design D13).</summary>
    public bool? ScoresCompletion { get; set; }

    /// <summary>Sent as true by "Add to watching" on an anime's page alone: the anime is
    /// picked up at the count it has, as Rewatching or Watching, whichever it is
    /// (fix-log-records-rewatches-and-undo design D8). Beside a status or a count it does
    /// nothing, since those say themselves what the entry becomes.</summary>
    public bool? PicksUpWatching { get; set; }

    private DateOnly? _startedAt;
    public DateOnly? StartedAt
    {
        get => _startedAt;
        set { _startedAt = value; HasStartedAt = true; }
    }

    [JsonIgnore]
    public bool HasStartedAt { get; private set; }

    private DateOnly? _completedAt;
    public DateOnly? CompletedAt
    {
        get => _completedAt;
        set { _completedAt = value; HasCompletedAt = true; }
    }

    [JsonIgnore]
    public bool HasCompletedAt { get; private set; }
}
