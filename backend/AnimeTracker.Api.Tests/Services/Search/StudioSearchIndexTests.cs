using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Search;

namespace AnimeTracker.Api.Tests.Services.Search;

// studio-search spec (add-my-top-anime-studio-search-and-instant-games task 3.1, design.md D8): which
// studios a query matches, their one order, and the posters of a studio's best-known anime.
public class StudioSearchIndexTests
{
    private static int _nextId;

    private static AnimeTitleProjection Anime(
        int id, string[] studios, int? popularity = null, string? picture = null, string? rating = null) =>
        new(id, $"Anime {id}", null, picture, popularity, [.. studios], rating);

    // `count` anime crediting one studio, for tests where only the number of them matters.
    private static IEnumerable<AnimeTitleProjection> Credits(string studio, int count) =>
        Enumerable.Range(0, count).Select(_ => Anime(Interlocked.Increment(ref _nextId), [studio]));

    private static List<string> Names(IEnumerable<AnimeTitleProjection> rows, string term, bool exact = false) =>
        StudioSearchIndex.Matches(StudioSearchIndex.Tally(rows), term, exact).ConvertAll(s => s.Name);

    private static StudioSearchRow Only(params AnimeTitleProjection[] rows) => Assert.Single(StudioSearchIndex.Tally(rows));

    // --- Which studios match, and in what order ---

    [Fact]
    public void AStartsWithMatchComesBeforeABiggerContainsMatch()
    {
        var rows = Credits("Big Anim", 5).Concat(Credits("Anim Works", 1)).ToList();

        Assert.Equal(["Anim Works", "Big Anim"], Names(rows, "anim"));
    }

    [Fact]
    public void WithinEachGroupMoreAnimeComesFirstThenTheAlphabet()
    {
        // No expected neighbour could come from the order given, the names alone or the counts alone.
        var rows = Credits("The Studio C", 1)
            .Concat(Credits("Studio Zebra", 3))
            .Concat(Credits("studio beta", 2))
            .Concat(Credits("Studio Alpha", 2))
            .Concat(Credits("Another Studio", 4))
            .Concat(Credits("Studio Gamma", 2))
            .Concat(Credits("Sunrise", 9))
            .ToList();

        Assert.Equal(
            ["Studio Zebra", "Studio Alpha", "studio beta", "Studio Gamma", "Another Studio", "The Studio C"],
            Names(rows, "studio"));
    }

    [Fact]
    public void NamesDifferingOnlyInCaseKeepOneOrder()
    {
        var rows = Credits("MAPPA", 1).Concat(Credits("Mappa", 1)).ToList();

        Assert.Equal(["MAPPA", "Mappa"], Names(rows, "mappa"));
        Assert.Equal(["MAPPA", "Mappa"], Names(rows.AsEnumerable().Reverse(), "mappa"));
    }

    [Theory]
    [InlineData("a1 pictures", "A-1 Pictures")]
    [InlineData("A-1Pictures", "A-1 Pictures")]
    [InlineData("diomedea", "Diomedéa")]
    [InlineData("DIOMEDÉA", "Diomedéa")]
    [InlineData("  deen ", "Studio Deen")]
    [InlineData("bones", "Bones")]
    public void CaseSpacingPunctuationAndAccentsDoNotMatter(string term, string expected)
    {
        var rows = Credits("A-1 Pictures", 1)
            .Concat(Credits("Diomedéa", 1)).Concat(Credits("Studio Deen", 1)).Concat(Credits("Bones", 1)).ToList();

        Assert.Equal([expected], Names(rows, term));
    }

    [Fact]
    public void AQuotedQueryMatchesOnlyAnEqualName()
    {
        var rows = Credits("MAPPA", 1).Concat(Credits("MAPPA Films", 4)).ToList();

        Assert.Equal(["MAPPA"], Names(rows, "mappa", exact: true));
        Assert.Equal(["MAPPA Films"], Names(rows, "Mappa-films", exact: true));
        Assert.Empty(Names(rows, "mapp", exact: true));
        Assert.Equal(["MAPPA Films", "MAPPA"], Names(rows, "mappa"));
    }

    [Theory]
    [InlineData("!!!")]
    [InlineData("")]
    [InlineData("   ")]
    public void AQueryWithNoLetterOrDigitMatchesNothing(string term)
    {
        var studios = StudioSearchIndex.Tally(Credits("MAPPA", 1));

        Assert.Empty(StudioSearchIndex.Matches(studios, term, exact: false));
        Assert.Empty(StudioSearchIndex.Matches(studios, term, exact: true));
        Assert.Null(StudioSearchIndex.Best(studios, term, exact: false));
    }

    [Fact]
    public void AnAnimesTitleFindsNoStudio()
    {
        var rows = new List<AnimeTitleProjection> { new(1, "Cowboy Bebop", "Cowboy Bebop", null, 1, ["Sunrise"]) };

        Assert.Empty(Names(rows, "cowboy bebop"));
    }

    // Best is worked out here a second time, the way it was before it became the first match: the
    // band, then the count, then the name.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BestIsTheFirstMatchForEveryQuery(bool exact)
    {
        string[] names = ["Studio Deen", "studio deen", "Deen Works", "A-1 Pictures", "A.C.G.T.", "Actas", "MAPPA", "Bones", "Bones Film", "Big Bones", "Diomedéa", "TMS Entertainment", "Entertainment One"];
        var rows = names.SelectMany((name, i) => Credits(name, i * 7 % 4 + 1)).ToList();
        var studios = StudioSearchIndex.Tally(rows);
        var found = 0;

        foreach (var term in new[] { "a", "studio", "deen", "bones", "\"bones\"", "entertainment", "e", "1", "diomedea", "mappa", "acgt", "zzz", "!!!" })
        {
            var key = new string(term.Normalize(System.Text.NormalizationForm.FormD).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            var expected = key.Length == 0
                ? null
                : studios
                    .Where(s => exact ? s.NormalizedName == key : s.NormalizedName.Contains(key))
                    .OrderBy(s => s.NormalizedName.StartsWith(key, StringComparison.Ordinal) ? 0 : 1)
                    .ThenByDescending(s => s.AnimeCount)
                    .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(s => s.Name, StringComparer.Ordinal)
                    .FirstOrDefault();

            Assert.Same(expected, StudioSearchIndex.Best(studios, term, exact));
            Assert.Same(expected, StudioSearchIndex.Matches(studios, term, exact).FirstOrDefault());
            if (expected is not null) found++;
        }

        Assert.True(found >= (exact ? 3 : 10), $"only {found} queries found a studio");
    }

    // --- The posters ---

    [Fact]
    public void AStudioHasTheThreeMostPopularPicturesMostPopularFirst()
    {
        var studio = Only(
            Anime(1, ["MAPPA"], 40, "40.jpg"),
            Anime(2, ["MAPPA"], 7, "7.jpg"),
            Anime(3, ["MAPPA"], 900, "900.jpg"),
            Anime(4, ["MAPPA"], 12, "12.jpg"));

        Assert.Equal(["7.jpg", "12.jpg", "40.jpg"], studio.Posters);
        Assert.Equal(["7.jpg", "12.jpg", "40.jpg"], studio.PostersWithoutRx);
        Assert.Equal(4, studio.AnimeCount);
    }

    [Fact]
    public void AnAnimeWithNoPictureIsPassedOverButCounted()
    {
        var studio = Only(
            Anime(1, ["MAPPA"], 1, null),
            Anime(2, ["MAPPA"], 2, "  "),
            Anime(3, ["MAPPA"], 3, "3.jpg"),
            Anime(4, ["MAPPA"], 4, "4.jpg"),
            Anime(5, ["MAPPA"], 5, "5.jpg"));

        Assert.Equal(["3.jpg", "4.jpg", "5.jpg"], studio.Posters);
        Assert.Equal(5, studio.AnimeCount);
    }

    [Fact]
    public void AnUnrankedAnimeComesLastThenById()
    {
        // MyAnimeList's 0 is no rank at all, not the best one.
        var studio = Only(
            Anime(30, ["MAPPA"], null, "none-30.jpg"),
            Anime(20, ["MAPPA"], 0, "zero-20.jpg"),
            Anime(10, ["MAPPA"], null, "none-10.jpg"),
            Anime(40, ["MAPPA"], 15000, "ranked.jpg"));

        Assert.Equal(["ranked.jpg", "none-10.jpg", "zero-20.jpg"], studio.Posters);
    }

    [Fact]
    public void WithoutRxTheNextMostPopularTakesThePlace()
    {
        var studio = Only(
            Anime(1, ["Studio X"], 1, "1.jpg", "pg_13"),
            Anime(2, ["Studio X"], 2, "2-rx.jpg", "rx"),
            Anime(3, ["Studio X"], 3, "3.jpg", "r+"),
            Anime(4, ["Studio X"], 4, "4.jpg"), // a rating MyAnimeList never gave hides nothing
            Anime(5, ["Studio X"], 5, "5.jpg", "g"));

        Assert.Equal(["1.jpg", "2-rx.jpg", "3.jpg"], studio.Posters);
        Assert.Equal(["1.jpg", "3.jpg", "4.jpg"], studio.PostersWithoutRx);
        Assert.Equal(5, studio.AnimeCount);
    }

    [Fact]
    public void AStudioWithOnlyRxAnimeKeepsItsCountAndShowsNone()
    {
        var studio = Only(
            Anime(1, ["Studio X"], 1, "1.jpg", "rx"),
            Anime(2, ["Studio X"], 2, "2.jpg", "rx"));

        Assert.Equal(["1.jpg", "2.jpg"], studio.Posters);
        Assert.Empty(studio.PostersWithoutRx);
        Assert.Equal(2, studio.AnimeCount);
    }

    [Fact]
    public void ACoProductionLendsItsPictureToEachOfItsStudiosOnce()
    {
        var studios = StudioSearchIndex.Tally(
        [
            Anime(1, ["Wit Studio", "MAPPA", "MAPPA", " "], 1, "shared.jpg"),
            Anime(2, ["MAPPA"], 2, "own.jpg"),
        ]);

        Assert.Equal(["shared.jpg", "own.jpg"], studios.Single(s => s.Name == "MAPPA").Posters);
        Assert.Equal(["shared.jpg"], studios.Single(s => s.Name == "Wit Studio").Posters);
        Assert.Equal(2, studios.Count);
    }
}
