using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Entries;

/// <summary>What raising an entry's count makes it: Watching, or Rewatching when it is a
/// rewatch.</summary>
public record EntryResumeDto(WatchStatus Status);
