using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AnimeTracker.Api.Services.Setup;

namespace AnimeTracker.Api.Services.Airing.AniList;

/// <summary>The AniList GraphQL client. <see cref="PostAsync{T}"/> is where every
/// request is paced, where AniList's rate-limit headers are read back into the
/// pacer, and where AniList's health is measured
/// (<see cref="AniListServiceHealth"/>, add-first-run-setup design D11 and D12):
/// one request is one strike or one success, however many anime it covered.</summary>
public class AniListClient(
    HttpClient http,
    AniListRequestPacer pacer,
    AniListServiceHealth health,
    ILogger<AniListClient> logger) : IAniListClient
{
    /// <summary>A 429 is retried this many times, so a request is attempted at most
    /// three times.</summary>
    private const int MaxRateLimitRetries = 2;

    /// <summary>How long to wait when a 429 comes with no <c>Retry-After</c>: AniList's
    /// rate-limit window.</summary>
    private static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromMinutes(1);

    // The media's studios, asked for on top of a lookup (studio-links design.md D7).
    // A lookup that can ask for them exists twice, as two plain strings, because whether
    // AniList honours GraphQL's @include(if:) here isn't verified and two strings can't
    // surprise us. The caller asks only when an anime it covers has a studio with no
    // stored id.
    private const string StudiosSelection = "studios { edges { node { id name } } }";

    // A related entry's AniList id is what tells the parts of a split anime apart
    // from other entries with the same idMal (AniListParts).
    private const string RelationsSelection = "relations { edges { relationType node { id idMal } } }";

    // idMal_in restricts Media to exactly the requested batch, so one page
    // always holds every result — no hasNextPage loop needed here, unlike
    // ScheduleQuery. A batch asks for at most 25 ids but sends them at perPage 50:
    // several media sharing one idMal then can't push a result off the page.
    private const string RelationsBatchQuery =
        "query ($idMalIn: [Int], $perPage: Int) { Page(page: 1, perPage: $perPage) { " +
        "media(idMal_in: $idMalIn, type: ANIME) { id idMal episodes " + RelationsSelection + " } } }";

    // The top-level airingSchedules query (unlike the nested Media.airingSchedule
    // field) filters by mediaId and isn't capped at 500 entries, so it returns a
    // long-runner's whole history once paged. No airingAt_greater floor: a full
    // fetch starts from the beginning. Media(id:) is folded into the same
    // request so status + nextAiringEpisode come back with no extra round-trip.
    private const string ScheduleQuery =
        "query ($mediaId: Int, $page: Int) { " +
        "Media(id: $mediaId) { status episodes nextAiringEpisode { episode airingAt } } " +
        "Page(page: $page, perPage: 50) { pageInfo { hasNextPage } " +
        "airingSchedules(mediaId: $mediaId, sort: TIME) { episode airingAt } } }";

    // The batched reads (add-first-run-setup design D10); a single lookup is a batch
    // of one. Sent at perPage 50 like the relations batch. A media page's hasNextPage
    // is not read, because it lies on a full page.
    private const string LookupBatchQuery =
        "query ($idMalIn: [Int], $perPage: Int) { Page(page: 1, perPage: $perPage) { " +
        "media(idMal_in: $idMalIn, type: ANIME) { id idMal status episodes nextAiringEpisode { episode airingAt } " +
        RelationsSelection + " } } }";

    private const string LookupBatchQueryWithStudios =
        "query ($idMalIn: [Int], $perPage: Int) { Page(page: 1, perPage: $perPage) { " +
        "media(idMal_in: $idMalIn, type: ANIME) { id idMal status episodes nextAiringEpisode { episode airingAt } " +
        RelationsSelection + " " + StudiosSelection + " } } }";

    // Just the studios of up to 25 media, for a studio link followed before the studio
    // is known. Sent at perPage 50 like the lookups, so two media sharing one idMal
    // can't push a result off the page.
    private const string StudiosBatchQuery =
        "query ($idMalIn: [Int], $perPage: Int) { Page(page: 1, perPage: $perPage) { " +
        "media(idMal_in: $idMalIn, type: ANIME) { idMal " + StudiosSelection + " } } }";

    private const string MediaBatchQuery =
        "query ($idIn: [Int], $perPage: Int) { Page(page: 1, perPage: $perPage) { " +
        "media(id_in: $idIn) { id status episodes nextAiringEpisode { episode airingAt } } } }";

    // Unlike the media pages, hasNextPage is exact here. Sorted by media and then
    // time, so one media's rows arrive as one contiguous block.
    private const string SchedulesBatchQuery =
        "query ($mediaIdIn: [Int], $page: Int) { Page(page: $page, perPage: 50) { pageInfo { hasNextPage } " +
        "airingSchedules(mediaId_in: $mediaIdIn, sort: [MEDIA_ID, TIME]) { mediaId episode airingAt } } }";

    private const int BatchPerPage = 50;

    /// <summary>AniList answers HTTP 400 past 5,000 entries, which is page 101 at 50
    /// a page.</summary>
    private const int MaxSchedulePages = 100;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<AniListMediaLookup?> LookupByMalIdAsync(int malId, bool withStudios = false, CancellationToken ct = default) =>
        (await LookupBatchByMalIdsAsync([malId], withStudios, ct)).GetValueOrDefault(malId);

    public async Task<IReadOnlyDictionary<int, AniListRelationsLookup>> GetRelationsBatchAsync(
        IReadOnlyList<int> malIds, CancellationToken ct = default)
    {
        var result = new Dictionary<int, AniListRelationsLookup>();
        if (malIds.Count == 0)
            return result;

        var response = await PostAsync<BatchMediaResponse>(
            new { query = RelationsBatchQuery, variables = new { idMalIn = malIds, perPage = BatchPerPage } }, ct);

        foreach (var (idMal, parts) in JoinByMalId(response))
            result[idMal] = new AniListRelationsLookup(parts[0].Id, ToRelationEdges(idMal, parts));

        return result;
    }

    public async Task<IReadOnlyDictionary<int, AniListMediaLookup>> LookupBatchByMalIdsAsync(
        IReadOnlyList<int> malIds, bool withStudios = false, CancellationToken ct = default)
    {
        if (malIds.Count > IAniListClient.MaxLookupBatch)
            throw new ArgumentException($"A lookup batch holds at most {IAniListClient.MaxLookupBatch} ids, got {malIds.Count}.", nameof(malIds));

        var result = new Dictionary<int, AniListMediaLookup>();
        if (malIds.Count == 0)
            return result;

        var response = await PostAsync<BatchMediaResponse>(
            new { query = withStudios ? LookupBatchQueryWithStudios : LookupBatchQuery, variables = new { idMalIn = malIds, perPage = BatchPerPage } }, ct);

        foreach (var (idMal, parts) in JoinByMalId(response))
            result[idMal] = ToLookup(idMal, parts);

        return result;
    }

    /// <summary>A batch answer as anime: for each MAL id, the media that make it up,
    /// first to last (<see cref="AniListParts.Join"/>). Each of its other media is
    /// logged and left out.</summary>
    private IEnumerable<(int MalId, List<BatchMedia> Parts)> JoinByMalId(BatchMediaResponse? response)
    {
        var byMalId = (response?.Data?.Page?.Media ?? []).Where(m => m.IdMal is not null).GroupBy(m => m.IdMal!.Value);
        foreach (var group in byMalId)
        {
            var media = group.DistinctBy(m => m.Id).ToDictionary(m => m.Id);
            var parts = AniListParts.Join(media.Values.Select(ToCandidate).ToList())
                .Select(p => media[p.AniListId])
                .ToList();

            foreach (var ignored in media.Keys.Except(parts.Select(p => p.Id)).Order())
                logger.LogWarning(
                    "AniList holds more than one media for MAL id {MalId}; keeping AniList id {AniListId}, ignoring {Ignored}.",
                    group.Key, parts[0].Id, ignored);

            yield return (group.Key, parts);
        }
    }

    private static AniListPartCandidate ToCandidate(BatchMedia media) =>
        new(media.Id, NormalizeEpisodes(media.Episodes), LinkedIds(media, "PREQUEL"), LinkedIds(media, "SEQUEL"));

    private static List<int> LinkedIds(BatchMedia media, string relationType) =>
        media.Relations?.Edges?
            .Where(e => e.RelationType == relationType)
            .Select(e => e.Node?.Id)
            .OfType<int>()
            .ToList() ?? [];

    private static AniListMediaLookup ToLookup(int idMal, List<BatchMedia> parts) =>
        new(
            parts[0].Id,
            // Where the anime stands: its first part that hasn't finished, else its last.
            (parts.FirstOrDefault(p => p.Status != "FINISHED") ?? parts[^1]).Status,
            parts.Min(p => ToInstant(p.NextAiringEpisode)),
            ToRelationEdges(idMal, parts),
            parts.Count == 1 ? NormalizeEpisodes(parts[0].Episodes) : null,
            parts.SelectMany(p => ToStudios(p.Studios)).DistinctBy(s => s.Id).ToList())
        {
            Parts = parts.Select(p => new AniListPart(p.Id, NormalizeEpisodes(p.Episodes))).ToList(),
        };

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<AniListStudio>>> GetStudiosByMalIdsAsync(
        IReadOnlyList<int> malIds, CancellationToken ct = default)
    {
        if (malIds.Count > IAniListClient.MaxLookupBatch)
            throw new ArgumentException($"A studios batch holds at most {IAniListClient.MaxLookupBatch} ids, got {malIds.Count}.", nameof(malIds));

        var result = new Dictionary<int, IReadOnlyList<AniListStudio>>();
        if (malIds.Count == 0)
            return result;

        var response = await PostAsync<StudiosBatchResponse>(
            new { query = StudiosBatchQuery, variables = new { idMalIn = malIds, perPage = BatchPerPage } }, ct);

        foreach (var media in response?.Data?.Page?.Media ?? [])
        {
            if (media.IdMal is not { } idMal)
                continue;

            // Two media for one MAL id: their studios are taken together, since a name
            // matched against either is a studio of that anime.
            var studios = ToStudios(media.Studios);
            result[idMal] = result.TryGetValue(idMal, out var already)
                ? already.Concat(studios).DistinctBy(s => s.Id).ToList()
                : studios;
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<int, AniListMediaState>> GetMediaBatchAsync(
        IReadOnlyList<int> aniListIds, CancellationToken ct = default)
    {
        if (aniListIds.Count > IAniListClient.MaxMediaBatch)
            throw new ArgumentException($"A media batch holds at most {IAniListClient.MaxMediaBatch} ids, got {aniListIds.Count}.", nameof(aniListIds));

        var result = new Dictionary<int, AniListMediaState>();
        if (aniListIds.Count == 0)
            return result;

        var response = await PostAsync<BatchMediaResponse>(
            new { query = MediaBatchQuery, variables = new { idIn = aniListIds, perPage = BatchPerPage } }, ct);

        foreach (var media in response?.Data?.Page?.Media ?? [])
            result[media.Id] = new AniListMediaState(media.Id, media.Status, ToInstant(media.NextAiringEpisode), NormalizeEpisodes(media.Episodes));

        return result;
    }

    public async Task<IReadOnlyList<int>> GetAiringSchedulesAsync(
        IReadOnlyList<int> aniListIds,
        Func<int, IReadOnlyList<AniListEpisode>, Task> onAnimeComplete,
        CancellationToken ct = default)
    {
        var requested = aniListIds.Distinct().OrderBy(id => id).ToList();
        if (requested.Count == 0)
            return [];

        var completed = new HashSet<int>();
        int? current = null;
        var rows = new List<AniListEpisode>();

        // The rows of the media being read are all here once the next media's
        // first row arrives, or the last page ends.
        async Task CompleteCurrentAsync()
        {
            if (current is not { } id)
                return;

            var complete = rows.OrderBy(e => e.AirsAtUtc).ToList();
            current = null;
            rows = [];
            completed.Add(id);
            await onAnimeComplete(id, complete);
        }

        for (var page = 1; page <= MaxSchedulePages; page++)
        {
            var response = await PostAsync<SchedulesBatchResponse>(
                new { query = SchedulesBatchQuery, variables = new { mediaIdIn = requested, page } }, ct);

            foreach (var node in response?.Data?.Page?.AiringSchedules ?? [])
            {
                if (!requested.Contains(node.MediaId))
                    continue;

                if (node.MediaId != current)
                {
                    await CompleteCurrentAsync();

                    if (completed.Contains(node.MediaId))
                    {
                        // Sorted by media, so a block never comes back. Were it
                        // to, saving its rows would replace a complete set.
                        logger.LogWarning("AniList returned airing rows for media {MediaId} again after its block ended; ignoring them.", node.MediaId);
                        continue;
                    }

                    current = node.MediaId;
                }

                if (current == node.MediaId)
                    rows.Add(new AniListEpisode(node.Episode, DateTimeOffset.FromUnixTimeSeconds(node.AiringAt)));
            }

            if (response?.Data?.Page?.PageInfo?.HasNextPage != true)
            {
                await CompleteCurrentAsync();

                // A media that never appeared has no rows. Called back empty, so
                // the caller can still record what it learned about it.
                foreach (var id in requested.Where(id => !completed.Contains(id)).ToList())
                {
                    completed.Add(id);
                    await onAnimeComplete(id, []);
                }

                return [];
            }
        }

        // Page 100 ended with more to come: the media being read lost its tail,
        // and everything after it was never reached.
        return requested.Where(id => !completed.Contains(id)).ToList();
    }

    // A studio edge with no node, or a node with no name, tells us nothing to match.
    private static List<AniListStudio> ToStudios(StudiosWrapper? studios) =>
        studios?.Edges?
            .Select(e => e.Node)
            .Where(n => n is { Name: not null } && !string.IsNullOrWhiteSpace(n.Name))
            .Select(n => new AniListStudio(n!.Id, n.Name!))
            .DistinctBy(s => s.Id)
            .ToList() ?? [];

    // Each edge once, since one row is stored for it, and none to the anime's own MAL
    // id: that is how AniList links the parts of a split anime.
    private static List<AniListRelationEdge> ToRelationEdges(int idMal, IEnumerable<BatchMedia> parts) =>
        parts.SelectMany(p => p.Relations?.Edges ?? [])
            .Where(e => e.RelationType is not null && e.Node?.IdMal != idMal)
            .Select(e => new AniListRelationEdge(e.RelationType!, e.Node?.IdMal))
            .Distinct()
            .ToList();

    public async Task<AniListScheduleResult> GetAiringScheduleAsync(int aniListId, CancellationToken ct = default)
    {
        var episodes = new List<AniListEpisode>();
        string? status = null;
        DateTimeOffset? nextAiringAt = null;
        int? totalEpisodes = null;

        var page = 1;
        while (true)
        {
            var response = await PostAsync<ScheduleResponse>(
                new { query = ScheduleQuery, variables = new { mediaId = aniListId, page } }, ct);
            if (response?.Data is not { } data)
                break;

            if (data.Media is { } media)
            {
                status = media.Status;
                nextAiringAt = ToInstant(media.NextAiringEpisode);
                totalEpisodes = NormalizeEpisodes(media.Episodes);
            }

            if (data.Page?.AiringSchedules is { } nodes)
                episodes.AddRange(nodes.Select(n => new AniListEpisode(n.Episode, DateTimeOffset.FromUnixTimeSeconds(n.AiringAt))));

            if (data.Page?.PageInfo?.HasNextPage != true)
                break;

            page++;
        }

        return new AniListScheduleResult(episodes.OrderBy(e => e.AirsAtUtc).ToList(), status, nextAiringAt, totalEpisodes);
    }

    private static DateTimeOffset? ToInstant(NextAiringEpisodeNode? node) =>
        node is null ? null : DateTimeOffset.FromUnixTimeSeconds(node.AiringAt);

    private static int? NormalizeEpisodes(int? episodes) => episodes is null or 0 ? null : episodes;

    private async Task<T?> PostAsync<T>(object body, CancellationToken ct) where T : class
    {
        for (var attempt = 0; ; attempt++)
        {
            await pacer.WaitAsync(ct);
            using var response = await SendAsync(body, ct);
            ObserveRateLimit(response);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // Every caller waits it out, not just this one, and the wait is
                // published before it begins so a reader can show it counting down.
                var wait = response.Headers.RetryAfter?.Delta ?? DefaultRetryAfter;
                health.SetThrottledUntil(pacer.BlockFor(wait));

                if (attempt < MaxRateLimitRetries)
                {
                    logger.LogWarning("AniList rate-limited; retrying in {Seconds}s.", wait.TotalSeconds);
                    continue;
                }

                // Still limited after every retry: AniList is not answering.
                health.RecordTemporaryFailure();
                response.EnsureSuccessStatusCode();
            }

            health.ClearThrottle();

            // A MAL id (or, for the schedule query, an AniList id) unknown to
            // AniList comes back as 404 — a normal "no data" answer here, not
            // an error worth surfacing.
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                health.RecordSuccess();
                return null;
            }

            // A 5xx is AniList failing; any other refusal (a 400 for a bad
            // query) is AniList answering, so it is no strike against it.
            if ((int)response.StatusCode >= 500)
                health.RecordTemporaryFailure();
            else
                health.RecordSuccess();
            response.EnsureSuccessStatusCode();

            return await ReadAnswerAsync<T>(response, ct);
        }
    }

    /// <summary>Sends one request. A network error or a timeout is a temporary
    /// failure of the service. The token here is the caller's own, so a
    /// cancellation that isn't theirs is a timeout.</summary>
    private async Task<HttpResponseMessage> SendAsync(object body, CancellationToken ct)
    {
        try
        {
            return await http.PostAsJsonAsync(string.Empty, body, ct);
        }
        catch (Exception ex) when (IsTemporaryFailure(ex, ct))
        {
            health.RecordTemporaryFailure();
            throw;
        }
    }

    /// <summary>Reads a successful response's body. A body with GraphQL
    /// <c>errors</c> and no <c>data</c> is a failed request, never an empty
    /// answer: read as "no data" it would record an anime as unknown to AniList
    /// when AniList simply couldn't answer.</summary>
    private async Task<T?> ReadAnswerAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : class
    {
        JsonElement root;
        try
        {
            root = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions, ct);
        }
        catch (Exception ex) when (IsTemporaryFailure(ex, ct))
        {
            // The answer was counted a success above, but it never arrived whole.
            health.RecordTemporaryFailure();
            throw;
        }

        if (GraphQlErrorWithoutData(root) is { } message)
        {
            health.RecordTemporaryFailure();
            throw new HttpRequestException($"AniList answered with an error and no data: {message}");
        }

        return root.ValueKind == JsonValueKind.Object ? root.Deserialize<T>(JsonOptions) : null;
    }

    private static bool IsTemporaryFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    /// <summary>The first error's message when the body reports errors and carries
    /// no data, else null.</summary>
    private static string? GraphQlErrorWithoutData(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (root.TryGetProperty("data", out var data) && data.ValueKind != JsonValueKind.Null)
            return null;

        if (!root.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() == 0)
            return null;

        return errors[0].ValueKind == JsonValueKind.Object
            && errors[0].TryGetProperty("message", out var message)
            && message.ValueKind == JsonValueKind.String
                ? message.GetString()
                : "unknown error";
    }

    private void ObserveRateLimit(HttpResponseMessage response)
    {
        var reset = HeaderNumber(response, "X-RateLimit-Reset");
        pacer.Observe(
            HeaderInt(response, "X-RateLimit-Limit"),
            HeaderInt(response, "X-RateLimit-Remaining"),
            // Epoch seconds. A value outside DateTimeOffset's range is no time at all.
            reset is > 0 and < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(reset.Value) : null);
    }

    private static int? HeaderInt(HttpResponseMessage response, string name) =>
        HeaderNumber(response, name) is { } number ? (int)Math.Min(number, int.MaxValue) : null;

    private static long? HeaderNumber(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values)
        && long.TryParse(values.FirstOrDefault(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    private sealed record BatchMediaResponse(BatchMediaData? Data);
    private sealed record BatchMediaData(BatchMediaPage? Page);
    private sealed record BatchMediaPage(List<BatchMedia>? Media);
    private sealed record BatchMedia(
        int Id, int? IdMal, string? Status, int? Episodes, NextAiringEpisodeNode? NextAiringEpisode, RelationsWrapper? Relations, StudiosWrapper? Studios);

    private sealed record StudiosBatchResponse(StudiosBatchData? Data);
    private sealed record StudiosBatchData(StudiosBatchPage? Page);
    private sealed record StudiosBatchPage(List<StudiosBatchMedia>? Media);
    private sealed record StudiosBatchMedia(int? IdMal, StudiosWrapper? Studios);
    private sealed record StudiosWrapper(List<StudiosEdge>? Edges);
    private sealed record StudiosEdge(StudiosNode? Node);
    private sealed record StudiosNode(int Id, string? Name);

    private sealed record SchedulesBatchResponse(SchedulesBatchData? Data);
    private sealed record SchedulesBatchData(SchedulesBatchPage? Page);
    private sealed record SchedulesBatchPage(SchedulePageInfo? PageInfo, List<SchedulesBatchNode>? AiringSchedules);
    private sealed record SchedulesBatchNode(int MediaId, int Episode, long AiringAt);

    private sealed record RelationsWrapper(List<RelationsEdge>? Edges);
    private sealed record RelationsEdge(string? RelationType, RelationsNode? Node);
    private sealed record RelationsNode(int? Id, int? IdMal);

    private sealed record ScheduleResponse(ScheduleData? Data);
    private sealed record ScheduleData(ScheduleMedia? Media, SchedulePage? Page);
    private sealed record ScheduleMedia(string? Status, int? Episodes, NextAiringEpisodeNode? NextAiringEpisode);
    private sealed record SchedulePage(SchedulePageInfo? PageInfo, List<ScheduleNode>? AiringSchedules);
    private sealed record SchedulePageInfo(bool HasNextPage);
    private sealed record ScheduleNode(int Episode, long AiringAt);
    private sealed record NextAiringEpisodeNode(int Episode, long AiringAt);
}
