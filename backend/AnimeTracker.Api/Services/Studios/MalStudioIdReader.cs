namespace AnimeTracker.Api.Services.Studios;

/// <summary>Reads a studio's MyAnimeList id from one anime's stored studios (add-studio-pages
/// design.md D11). <c>AnimeMetadata.Studios</c> and <c>AnimeMetadata.MalStudioIds</c> are
/// written together, in one order, by every writer, so the id at a name's place is that
/// studio's. A row whose two lists differ in length was not written that way (its ids
/// predate a write of its names, or were never kept), so it answers no id for any name.</summary>
public static class MalStudioIdReader
{
    /// <summary>The id kept for the studio named <paramref name="name"/>, matched exactly and
    /// case-sensitively as every studio feature matches it, or null when the row holds no
    /// ids, its lists differ in length, or it doesn't credit the name.</summary>
    public static int? IdOf(IReadOnlyList<string>? studios, IReadOnlyList<int>? malStudioIds, string name)
    {
        if (studios is null || malStudioIds is null || studios.Count != malStudioIds.Count)
            return null;

        for (var i = 0; i < studios.Count; i++)
        {
            if (string.Equals(studios[i], name, StringComparison.Ordinal))
                return malStudioIds[i];
        }
        return null;
    }
}
