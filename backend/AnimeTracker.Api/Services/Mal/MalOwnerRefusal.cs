using System.Net;
using System.Text.Json;

namespace AnimeTracker.Api.Services.Mal;

/// <summary>Tells MyAnimeList's refusal of a list its owner keeps private from its throttling
/// (compare-with-a-mal-user design.md D4). Both are a 403, so only what the answer says tells them
/// apart. Taking every 403 for a private list would call a public one private whenever MyAnimeList
/// is busy.</summary>
internal static class MalOwnerRefusal
{
    private const string ErrorCode = "not_permitted";

    /// <summary>True for a 403 whose body is JSON with <c>"error":"not_permitted"</c>. Any other
    /// 403 (another error code, HTML, broken JSON, no body) is not one. Reading the body buffers
    /// it, so whoever gets the response next can read it again.</summary>
    public static async Task<bool> IsOneAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode != HttpStatusCode.Forbidden)
            return false;

        byte[] body;
        try
        {
            body = await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            // Cut off part way, so it says nothing. What came of it can't be read a second time.
            response.Content = new ByteArrayContent([]);
            return false;
        }

        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String
                && error.ValueEquals(ErrorCode);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
