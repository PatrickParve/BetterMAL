using AnimeTracker.Api.Services.Airing.AniList;

namespace AnimeTracker.Api.Tests.Services.Airing.AniList;

// episode-airing-data spec, "AniList entries for one MyAnimeList entry are joined"
// (which entries, and in what order) and "A joined part's episodes continue the
// count"; design D2 and D3. Made-up entries, and Steel Ball Run's as AniList held
// them on 28 December 2026.
public class AniListPartsTests
{
    private static AniListPartCandidate Entry(int id, int? episodes = 12, int[]? prequels = null, int[]? sequels = null) =>
        new(id, episodes, prequels ?? [], sequels ?? []);

    private static int[] Join(params AniListPartCandidate[] entries) =>
        AniListParts.Join(entries).Select(p => p.AniListId).ToArray();

    /// <summary>Episodes with these numbers, a week apart from <paramref name="firstAirsOn"/>.</summary>
    private static List<AniListEpisode> Episodes(int first, int last, DateTimeOffset? firstAirsOn = null)
    {
        var start = firstAirsOn ?? new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        return Enumerable.Range(first, last - first + 1)
            .Select(n => new AniListEpisode(n, start.AddDays(7 * (n - first))))
            .ToList();
    }

    private static IReadOnlyList<AniListEpisode> Number(params (int? Total, List<AniListEpisode> Episodes)[] parts) =>
        AniListParts.Number(parts.Select(p => (p.Total, (IReadOnlyList<AniListEpisode>)p.Episodes)).ToList());

    private static int[] Numbers(IEnumerable<AniListEpisode> episodes) => episodes.Select(e => e.Episode).ToArray();

    // --- Which entries, and in what order ---

    [Fact]
    public void TwoPartsOfOneShowAreJoinedAndGiveTwelveEpisodes()
    {
        // 1st STAGE, and 2nd & 3rd STAGE, whose sequel 220622 has no MAL id yet and so
        // isn't among the entries for Steel Ball Run's.
        var first = Entry(190327, episodes: 1, sequels: [210482]);
        var second = Entry(210482, episodes: 11, prequels: [190327], sequels: [220622]);

        var parts = AniListParts.Join([first, second]);

        Assert.Equal([190327, 210482], parts.Select(p => p.AniListId));
        var run = Number(
            (parts[0].Episodes, Episodes(1, 1, new DateTimeOffset(2026, 3, 19, 7, 0, 0, TimeSpan.Zero))),
            (parts[1].Episodes, Episodes(1, 11, new DateTimeOffset(2026, 9, 25, 7, 0, 0, TimeSpan.Zero))));
        Assert.Equal(Enumerable.Range(1, 12), Numbers(run));
    }

    [Fact]
    public void AnEntryThatIsNotLinkedIsLeftOut()
    {
        Assert.Equal([600], Join(Entry(700), Entry(600)));
    }

    [Theory]
    [InlineData(new[] { 0, 1, 2 })]
    [InlineData(new[] { 2, 1, 0 })]
    [InlineData(new[] { 1, 2, 0 })]
    [InlineData(new[] { 2, 0, 1 })]
    public void ThreePartsGivenInAnyOrderComeBackFirstToLast(int[] order)
    {
        AniListPartCandidate[] parts =
        [
            Entry(10, sequels: [20]),
            Entry(20, prequels: [10], sequels: [30]),
            Entry(30, prequels: [20]),
        ];

        Assert.Equal([10, 20, 30], Join(order.Select(i => parts[i]).ToArray()));
    }

    [Fact]
    public void ALinkOnlyTheEarlierEntryHasStillJoinsTheTwo()
    {
        Assert.Equal([10, 20], Join(Entry(20), Entry(10, sequels: [20])));
    }

    [Fact]
    public void ALinkOnlyTheLaterEntryHasStillJoinsTheTwo()
    {
        Assert.Equal([10, 20], Join(Entry(10), Entry(20, prequels: [10])));
    }

    [Fact]
    public void AChainWhoseFirstPartIsNotTheLowestAniListIdStartsAtItsFirstPart()
    {
        // The lowest id is the middle one.
        var chain = Join(
            Entry(10, prequels: [30], sequels: [20]),
            Entry(20, prequels: [10]),
            Entry(30, sequels: [10]));

        Assert.Equal([30, 10, 20], chain);
    }

    [Fact]
    public void LinksThatGoRoundInACircleStillComeToAnEndStartingAtTheLowestId()
    {
        var circle = Join(
            Entry(20, sequels: [30]),
            Entry(30, sequels: [10]),
            Entry(10, sequels: [20]));

        Assert.Equal([10, 20, 30], circle);
        // Two entries that each call the other its sequel.
        Assert.Equal([10, 20], Join(Entry(10, sequels: [20]), Entry(20, sequels: [10])));
    }

    [Fact]
    public void WhereAStepCouldGoTwoWaysTheLowestIdIsTaken()
    {
        Assert.Equal([10, 20], Join(Entry(10, sequels: [30, 20]), Entry(20), Entry(30)));
    }

    [Fact]
    public void OneEntryAloneComesBackUnchanged()
    {
        // A link to an entry that isn't among them leads nowhere.
        var alone = Entry(10, episodes: null, prequels: [5], sequels: [20]);

        Assert.Same(alone, Assert.Single(AniListParts.Join([alone])));
    }

    [Fact]
    public void JoiningStopsAfterAPartWithNoTotal()
    {
        Assert.Equal([10], Join(Entry(10, episodes: null, sequels: [20]), Entry(20)));
        Assert.Equal(
            [10, 20],
            Join(Entry(10, sequels: [20]), Entry(20, episodes: null, sequels: [30]), Entry(30)));
    }

    // --- The numbering ---

    [Fact]
    public void NumbersThatStartOverInTheSecondPartContinueTheCountEachWithItsOwnAirInstant()
    {
        var second = Episodes(1, 11, new DateTimeOffset(2026, 9, 25, 7, 0, 0, TimeSpan.Zero));

        var run = Number((1, Episodes(1, 1)), (11, second));

        Assert.Equal(Enumerable.Range(1, 12), Numbers(run));
        Assert.Equal(second.Select(e => e.AirsAtUtc), run.Skip(1).Select(e => e.AirsAtUtc));
    }

    [Fact]
    public void NumbersThatAlreadyContinueAreKept()
    {
        var run = Number((12, Episodes(1, 12)), (12, Episodes(13, 24)));

        Assert.Equal(Enumerable.Range(1, 24), Numbers(run));
    }

    [Fact]
    public void NothingAfterAPartOfUnknownLengthIsNumbered()
    {
        var run = Number((null, Episodes(1, 3)), (12, Episodes(1, 12)));

        Assert.Equal([1, 2, 3], Numbers(run));
    }

    [Fact]
    public void EveryLaterPartIsNumberedAfterAllThePartsBeforeIt()
    {
        var run = Number((12, Episodes(1, 12)), (13, Episodes(1, 13)), (12, Episodes(1, 12)));

        Assert.Equal(Enumerable.Range(1, 37), Numbers(run));
    }

    [Fact]
    public void APartWithoutDatesStillTakesItsPlaceInTheCount()
    {
        var run = Number((12, []), (12, Episodes(1, 3)));

        Assert.Equal([13, 14, 15], Numbers(run));
    }

    [Fact]
    public void WhereTwoPartsClaimOneNumberTheEarlierPartKeepsIt()
    {
        // The first part has one episode more than its stated total.
        var first = Episodes(1, 13);
        var second = Episodes(1, 2, new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));

        var run = Number((12, first), (12, second));

        Assert.Equal(Enumerable.Range(1, 14), Numbers(run));
        Assert.Equal(first[12].AirsAtUtc, run[12].AirsAtUtc);
        Assert.Equal(second[1].AirsAtUtc, run[13].AirsAtUtc);
    }

    [Fact]
    public void OnePartKeepsItsNumbersAsTheyAre()
    {
        var alone = Episodes(5, 28);

        Assert.Equal(alone, Number((28, alone)));
    }
}
