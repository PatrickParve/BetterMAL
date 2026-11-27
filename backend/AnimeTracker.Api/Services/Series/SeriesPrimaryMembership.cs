using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Series;

/// <summary>The one rule for "which series is this anime in"
/// (fix-series-links-followed-breaks-and-settings-dot design.md D3). A build
/// should never leave an anime with two primary memberships (D1), but if one
/// ever does, every lookup still has to resolve the same one. The anime's own
/// story-component (Core) membership wins, then the series with the lower
/// identifier. An unordered <c>FirstOrDefault</c> over primary rows let the
/// database pick, and it picked the 1989 Ranma ½ series for the 2024 seasons.
///
/// Every anime→series lookup goes through here: the series read, the
/// relation-confidence fallback, Build all series' "already covered" check
/// and setup's. A reader that only asks whether *any* primary membership
/// exists (the detail page's <c>InSeries</c>) doesn't need the order.
///
/// The rule is written twice, once for a database query and once for rows
/// already loaded, because the bulk readers load every candidate row in one
/// query and pick per anime in memory. Keep the two in step.</summary>
internal static class SeriesPrimaryMembership
{
    private const string CoreKind = nameof(MembershipKind.Core);

    /// <summary><paramref name="animeId"/>'s primary memberships, best first.
    /// Take the first one for the anime's series.</summary>
    public static IQueryable<SeriesMember> PrimaryMembershipsOf(this IQueryable<SeriesMember> memberships, int animeId) =>
        memberships
            .Where(m => m.AnimeId == animeId && m.IsPrimary)
            .OrderBy(m => m.MembershipKind == CoreKind ? 0 : 1)
            .ThenBy(m => m.SeriesId);

    /// <summary>The same pick as <see cref="PrimaryMembershipsOf"/>, for many
    /// anime at once. <paramref name="primaryRows"/> are primary memberships
    /// already loaded, in any projection. The result holds one row per
    /// anime.</summary>
    public static Dictionary<int, T> PickPerAnime<T>(
        IEnumerable<T> primaryRows, Func<T, int> animeId, Func<T, string> membershipKind, Func<T, int> seriesId) =>
        primaryRows
            .GroupBy(animeId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(r => membershipKind(r) == CoreKind ? 0 : 1).ThenBy(seriesId).First());
}
