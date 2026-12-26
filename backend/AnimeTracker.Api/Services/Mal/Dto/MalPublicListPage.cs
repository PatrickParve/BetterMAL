namespace AnimeTracker.Api.Services.Mal.Dto;

/// <summary>One page of another user's public anime list, as <see cref="IMalPublicListClient"/>
/// reads it (compare-with-a-mal-user design.md D3). <c>Data</c> is null when the answer holds no
/// list at all, which is not the same as an empty one.</summary>
public class MalPublicListPage
{
    public List<MalPublicListEdge>? Data { get; set; }
    public MalPaging? Paging { get; set; }
}

public class MalPublicListEdge
{
    public MalAnimeNode? Node { get; set; }
    public MalPublicListStatus? ListStatus { get; set; }
}

/// <summary>Another user's list status for one anime. Kept apart from <see cref="MalListStatus"/>
/// because of <see cref="IsRewatching"/>, which the app never asks for or models on my own list
/// (fix-mal-paging-and-token-refresh-race design.md D3).</summary>
public class MalPublicListStatus
{
    public string? Status { get; set; } // watching, completed, on_hold, dropped, plan_to_watch
    public int? Score { get; set; } // 0 = not scored
    public int? NumEpisodesWatched { get; set; }
    public bool? IsRewatching { get; set; }
    public int? NumTimesRewatched { get; set; }
}
