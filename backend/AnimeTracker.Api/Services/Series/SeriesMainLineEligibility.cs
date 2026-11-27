using AnimeTracker.Api.Models;

namespace AnimeTracker.Api.Services.Series;

/// <summary>The main-line-eligibility predicate, extracted out of
/// <c>SeriesGraphBuilder.ClassifyMainLineChain</c> (split-series-by-version
/// design.md decision 1, task 4.1) so the version partition can decide which
/// members may anchor a telling using the same rule a single-telling build
/// already classifies its main line with. A member is ineligible when its
/// media type is <c>special</c>/<c>music</c>/<c>pv</c>, when it's a recap of
/// another member (<see cref="SeriesRelations.FindRecapIds"/>), or when it's
/// side content of another member (<see cref="SeriesRelations.FindSideContentIds"/>).
/// Evaluated over whichever member set is passed in — a single telling's own
/// members for main-line classification, or the whole undivided component for
/// anchor eligibility, which must be decided before the component is
/// partitioned so the answer never depends on which telling a build was
/// seeded from.
///
/// <see cref="FindReasons"/> keeps the three reasons apart, because the
/// main-line chain re-admits a member that is ineligible only as side content
/// when it sits between two members of the chain
/// (fix-series-links-followed-breaks-and-settings-dot design.md D8).
/// <see cref="FindIneligibleIds"/> is the combined answer, with no
/// exception.</summary>
public static class SeriesMainLineEligibility
{
    /// <summary>The three reasons a member can't be main line, each its own
    /// set: media type, recap, side content. A member can be in more than
    /// one.</summary>
    public sealed record IneligibilityReasons(HashSet<int> ByMediaType, HashSet<int> Recaps, HashSet<int> SideContent)
    {
        public HashSet<int> All()
        {
            var all = new HashSet<int>(ByMediaType);
            all.UnionWith(Recaps);
            all.UnionWith(SideContent);
            return all;
        }
    }

    public static IneligibilityReasons FindReasons(List<AnimeMetadata> members)
    {
        var candidateIds = members.Select(m => m.Id).ToHashSet();
        var ownEdges = members
            .SelectMany(m => m.RelatedAnime.Select(r => (OwnerId: m.Id, r.RelatedAnimeId, r.RelationType)))
            .ToList();

        var byMediaType = members
            .Where(m => m.MediaType is "special" or "music" or "pv")
            .Select(m => m.Id)
            .ToHashSet();

        return new IneligibilityReasons(
            byMediaType,
            SeriesRelations.FindRecapIds(ownEdges, candidateIds),
            SeriesRelations.FindSideContentIds(ownEdges, candidateIds));
    }

    public static HashSet<int> FindIneligibleIds(List<AnimeMetadata> members) => FindReasons(members).All();
}
