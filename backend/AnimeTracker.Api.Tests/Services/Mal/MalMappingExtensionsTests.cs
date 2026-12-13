using System.Text.Json;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Studios;
using AnimeTracker.Api.Tests.Data.Repositories;

namespace AnimeTracker.Api.Tests.Services.Mal;

// mal-write-sync "Rewatching is pushed to MyAnimeList as watching" (tasks.md
// 5.7) — the test that would have caught ToMalStatusString's `_ => throw`
// going unhandled for the new enum value.
public class MalMappingExtensionsTests
{
    [Fact]
    public void RewatchingIsPushedAsWatching()
    {
        Assert.Equal("watching", WatchStatus.Rewatching.ToMalStatusString());
    }

    [Theory]
    [InlineData("watching", WatchStatus.Watching)]
    [InlineData("completed", WatchStatus.Completed)]
    [InlineData("on_hold", WatchStatus.OnHold)]
    [InlineData("dropped", WatchStatus.Dropped)]
    [InlineData("plan_to_watch", WatchStatus.PlanToWatch)]
    public void TryToWatchStatusMapsEveryKnownMalStatusString(string malStatus, WatchStatus expected)
    {
        Assert.True(malStatus.TryToWatchStatus(out var status));
        Assert.Equal(expected, status);
    }

    [Fact]
    public void TryToWatchStatusReturnsFalseForAnUnknownString()
    {
        Assert.False("rewatching_v2".TryToWatchStatus(out _));
    }

    [Fact]
    public void ToWatchStatusStillThrowsOnAnUnknownString()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => "rewatching_v2".ToWatchStatus());
    }

    [Fact]
    public void HasRecognizedStatusIsTrueForANullMalListStatus()
    {
        Assert.True(((MalListStatus?)null).HasRecognizedStatus());
    }

    [Fact]
    public void HasRecognizedStatusIsTrueForANullStatusString()
    {
        Assert.True(new MalListStatus { Status = null }.HasRecognizedStatus());
    }

    [Theory]
    [InlineData("watching")]
    [InlineData("completed")]
    [InlineData("on_hold")]
    [InlineData("dropped")]
    [InlineData("plan_to_watch")]
    public void HasRecognizedStatusIsTrueForEachKnownString(string malStatus)
    {
        Assert.True(new MalListStatus { Status = malStatus }.HasRecognizedStatus());
    }

    [Fact]
    public void HasRecognizedStatusIsFalseForAnUnknownString()
    {
        Assert.False(new MalListStatus { Status = "rewatching_v2" }.HasRecognizedStatus());
    }

    [Theory]
    [InlineData(WatchStatus.Watching, "watching")]
    [InlineData(WatchStatus.Completed, "completed")]
    [InlineData(WatchStatus.OnHold, "on_hold")]
    [InlineData(WatchStatus.Dropped, "dropped")]
    [InlineData(WatchStatus.PlanToWatch, "plan_to_watch")]
    [InlineData(WatchStatus.Rewatching, "watching")]
    public void EveryLocallyDefinedStatusMapsToAMalStatusValue(WatchStatus status, string expected)
    {
        Assert.Equal(expected, status.ToMalStatusString());
    }

    private static AnimeMetadata OverriddenAnime() => new()
    {
        Id = 1,
        Title = "Original Title",
        SelectedPictureUrl = "https://mal/chosen.jpg",
        PictureUrl = "https://mal/chosen.jpg",
        MalPictureUrl = "https://mal/old-main.jpg",
    };

    private static MalAnimeNode NodeWithMainPicture(string url) => new()
    {
        Id = 1,
        Title = "Original Title",
        MainPicture = new MalMainPicture { Large = url },
    };

    [Fact]
    public void OverriddenRowSurvivesApplyTo()
    {
        var anime = OverriddenAnime();
        NodeWithMainPicture("https://mal/new-main.jpg").ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal("https://mal/chosen.jpg", anime.PictureUrl);
        Assert.Equal("https://mal/new-main.jpg", anime.MalPictureUrl);
        Assert.Equal("https://mal/chosen.jpg", anime.SelectedPictureUrl); // the choice is untouched by a MAL sync
        Assert.Null(anime.SelectedPictureModifiedAt); // no MAL sync writes this timestamp (design.md D4)
    }

    [Fact]
    public void OverriddenRowSurvivesApplyLeanTo()
    {
        var anime = OverriddenAnime();
        NodeWithMainPicture("https://mal/new-main.jpg").ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal("https://mal/chosen.jpg", anime.PictureUrl);
        Assert.Equal("https://mal/new-main.jpg", anime.MalPictureUrl);
        Assert.Equal("https://mal/chosen.jpg", anime.SelectedPictureUrl);
        Assert.Null(anime.SelectedPictureModifiedAt);
    }

    [Fact]
    public void UnoverriddenRowFollowsMalMainPictureThroughApplyTo()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T", PictureUrl = "https://mal/old.jpg", MalPictureUrl = "https://mal/old.jpg" };
        NodeWithMainPicture("https://mal/new.jpg").ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal("https://mal/new.jpg", anime.PictureUrl);
        Assert.Equal("https://mal/new.jpg", anime.MalPictureUrl);
        Assert.Null(anime.SelectedPictureUrl);
    }

    [Fact]
    public void UnoverriddenRowFollowsMalMainPictureThroughApplyLeanTo()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T", PictureUrl = "https://mal/old.jpg", MalPictureUrl = "https://mal/old.jpg" };
        NodeWithMainPicture("https://mal/new.jpg").ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal("https://mal/new.jpg", anime.PictureUrl);
        Assert.Equal("https://mal/new.jpg", anime.MalPictureUrl);
        Assert.Null(anime.SelectedPictureUrl);
    }

    // 7.6: the invariant PictureUrl == SelectedPictureUrl ?? MalPictureUrl
    // holds after a full and a lean upsert, with and without a stored choice.
    [Theory]
    [InlineData(null)]
    [InlineData("https://mal/chosen.jpg")]
    public void ApplyToAlwaysLeavesPictureUrlEqualToSelectedPictureUrlOrMalPictureUrl(string? selectedPictureUrl)
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T", SelectedPictureUrl = selectedPictureUrl };
        NodeWithMainPicture("https://mal/main.jpg").ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(anime.SelectedPictureUrl ?? anime.MalPictureUrl, anime.PictureUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://mal/chosen.jpg")]
    public void ApplyLeanToAlwaysLeavesPictureUrlEqualToSelectedPictureUrlOrMalPictureUrl(string? selectedPictureUrl)
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T", SelectedPictureUrl = selectedPictureUrl };
        NodeWithMainPicture("https://mal/main.jpg").ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(anime.SelectedPictureUrl ?? anime.MalPictureUrl, anime.PictureUrl);
    }

    [Fact]
    public void PicturesNullNodeLeavesStoredSetAndTimestampAlone()
    {
        var syncedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var anime = new AnimeMetadata
        {
            Id = 1,
            Title = "T",
            PictureUrls = ["https://mal/existing.jpg"],
            PicturesSyncedAt = syncedAt,
        };

        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.Pictures = null;
        node.ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(["https://mal/existing.jpg"], anime.PictureUrls);
        Assert.Equal(syncedAt, anime.PicturesSyncedAt);
    }

    // design.md D8 (refine-sync-status-and-episode-totals tasks.md 1.3/9.9):
    // ApplyTo/ApplyLeanTo write MalTotalEpisodes rather than TotalEpisodes
    // directly, then re-derive the effective total through ResolveTotalEpisodes.
    [Fact]
    public void ApplyToWritesMalTotalEpisodesAndDerivesTheEffectiveTotal()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T" };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.NumEpisodes = 24;

        node.ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(24, anime.MalTotalEpisodes);
        Assert.Equal(24, anime.TotalEpisodes);
    }

    [Fact]
    public void ApplyToNormalisesAZeroEpisodeCountToNull()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T" };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.NumEpisodes = 0;

        node.ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.Null(anime.MalTotalEpisodes);
        Assert.Null(anime.TotalEpisodes);
    }

    [Fact]
    public void ApplyToWithALaterMalTotalSupersedesAPreviouslyFilledAniListTotal()
    {
        // design.md D8: MAL wins whenever it has a figure — a MAL total that
        // arrives after an AniList fallback was already stored supersedes it.
        var anime = new AnimeMetadata { Id = 1, Title = "T", AniListTotalEpisodes = 12, TotalEpisodes = 12 };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.NumEpisodes = 24;

        node.ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(24, anime.MalTotalEpisodes);
        Assert.Equal(12, anime.AniListTotalEpisodes); // untouched
        Assert.Equal(24, anime.TotalEpisodes);
    }

    [Fact]
    public void ApplyToReportingNoEpisodeCountDoesNotBlankAPreviouslyFilledAniListTotal()
    {
        // design.md D8: a MAL refresh that still reports nothing must not
        // blank a total AniList already filled in.
        var anime = new AnimeMetadata { Id = 1, Title = "T", AniListTotalEpisodes = 12, TotalEpisodes = 12 };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.NumEpisodes = null;

        node.ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.Null(anime.MalTotalEpisodes);
        Assert.Equal(12, anime.AniListTotalEpisodes);
        Assert.Equal(12, anime.TotalEpisodes); // still resolves through AniList's figure
    }

    [Fact]
    public void ApplyLeanToWritesMalTotalEpisodesAndDerivesTheEffectiveTotal()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T" };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.NumEpisodes = 13;

        node.ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(13, anime.MalTotalEpisodes);
        Assert.Equal(13, anime.TotalEpisodes);
    }

    [Fact]
    public void ApplyLeanToStillLeavesRichFieldsAlone()
    {
        var anime = new AnimeMetadata
        {
            Id = 1,
            Title = "T",
            Synopsis = "Existing synopsis",
            Genres = ["Action"],
            AiringStatus = "finished_airing",
        };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.NumEpisodes = 13;

        node.ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(13, anime.TotalEpisodes);
        Assert.Equal("Existing synopsis", anime.Synopsis);
        Assert.Equal(["Action"], anime.Genres);
        Assert.Equal("finished_airing", anime.AiringStatus); // rich/detail-only field, untouched by a lean upsert
    }

    // --- add-studio-pages tasks 1.1/1.2 (design.md D2): a listing writes the studios it carries ---

    [Fact]
    public void ApplyLeanToReplacesTheStoredStudiosWithTheListingsOwn()
    {
        // Was ApplyLeanToLeavesTheStoredStudiosAlone: a listing now writes the studios it
        // carries, the same list a full fetch writes from the same MyAnimeList data.
        var anime = new AnimeMetadata { Id = 1, Title = "T", Studios = ["Bones", "Aniplex"] };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.Studios = [new MalStudio { Id = 9, Name = "Someone Else" }];

        node.ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(["Someone Else"], anime.Studios);
    }

    [Fact]
    public void ApplyLeanToWritesEveryCreditedStudioInMalOrderAndSkipsABlankName()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T" }; // stored from a listing before this change
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.Studios =
        [
            new MalStudio { Id = 569, Name = "MAPPA" },
            new MalStudio { Id = 7, Name = "  " },
            new MalStudio { Id = 200, Name = "Tezuka Productions" },
        ];

        node.ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(["MAPPA", "Tezuka Productions"], anime.Studios);
    }

    [Fact]
    public void ApplyLeanToWritesAnEmptyListWhenMalCreditsNoStudio()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T", Studios = ["Old Studio"] };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.Studios = [];

        node.ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.NotNull(anime.Studios);
        Assert.Empty(anime.Studios);
    }

    [Fact]
    public void ApplyLeanToLeavesTheStoredStudiosAloneWhenTheNodeHasNoStudiosField()
    {
        List<string> stored = ["Bones", "Aniplex"];
        var anime = new AnimeMetadata { Id = 1, Title = "T", Studios = stored };
        var node = NodeWithMainPicture("https://mal/main.jpg"); // an answer that didn't ask for studios
        Assert.Null(node.Studios);

        node.ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.Same(stored, anime.Studios);
        Assert.Equal(["Bones", "Aniplex"], anime.Studios);
    }

    [Fact]
    public void ALeanRowCarriesTheStudiosAndOneFromANodeWithoutThemHasNone()
    {
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.Studios = [new MalStudio { Id = 4, Name = "Bones" }, new MalStudio { Id = 6, Name = "Aniplex" }];

        Assert.Equal(["Bones", "Aniplex"], node.ToLeanAnimeMetadata(DateTimeOffset.UtcNow).Studios);
        Assert.Null(NodeWithMainPicture("https://mal/main.jpg").ToLeanAnimeMetadata(DateTimeOffset.UtcNow).Studios);
    }

    [Fact]
    public void ApplyLeanToChangesNoColumnButTheLeanFieldsAndTheStudios()
    {
        // Every column distinctive, and a node differing from it in every field, the rich ones
        // included: a lean write of anything but the listing's own fields and the studios shows.
        var target = AnimeMetadataFixture.FullyPopulatedAnime(7);
        var before = ColumnValues(target);
        var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

        EveryFieldNode().ApplyLeanTo(target, now);

        var after = ColumnValues(target);
        string[] written =
        [
            nameof(AnimeMetadata.Title), nameof(AnimeMetadata.EnglishTitle), nameof(AnimeMetadata.MalPictureUrl),
            nameof(AnimeMetadata.PictureUrl), nameof(AnimeMetadata.MalScore), nameof(AnimeMetadata.MediaType),
            nameof(AnimeMetadata.Rating), nameof(AnimeMetadata.MalTotalEpisodes), nameof(AnimeMetadata.TotalEpisodes),
            nameof(AnimeMetadata.PopularityRank), nameof(AnimeMetadata.Rank), nameof(AnimeMetadata.LastScoreSyncedAt),
            nameof(AnimeMetadata.Studios), nameof(AnimeMetadata.MalStudioIds),
        ];
        foreach (var (column, value) in before)
        {
            if (written.Contains(column))
                continue;
            Assert.True(value == after[column], $"{column} was {value} and is now {after[column]}");
        }
        Assert.Equal(["Bones"], target.Studios);
        Assert.Equal([4], target.MalStudioIds);
        Assert.Equal("Other title", target.Title);
        Assert.Equal(now, target.LastScoreSyncedAt);
        Assert.Empty(target.RelatedAnime);
    }

    [Fact]
    public void ApplyToStoresEveryCreditedStudioInMalOrder()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T", Studios = ["Old Studio"] };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.Studios =
        [
            new MalStudio { Id = 4, Name = "Bones" },
            new MalStudio { Id = 6, Name = "Aniplex" },
            new MalStudio { Id = 7, Name = "  " },
        ];

        node.ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.Equal(["Bones", "Aniplex"], anime.Studios);
    }

    [Fact]
    public void ApplyToStoresAnEmptyListWhenMalCreditsNoStudio()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T", Studios = ["Old Studio"] };
        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.Studios = [];

        node.ApplyTo(anime, DateTimeOffset.UtcNow);

        Assert.NotNull(anime.Studios);
        Assert.Empty(anime.Studios);
    }

    [Fact]
    public void ABasicRowStoresEveryCreditedStudioInMalOrder()
    {
        var node = ListNode();
        node.Studios = [new MalStudio { Id = 4, Name = "Bones" }, new MalStudio { Id = 6, Name = "Aniplex" }];

        var row = node.ToBasicAnimeMetadata(DateTimeOffset.UtcNow);

        Assert.Equal(["Bones", "Aniplex"], row.Studios);
    }

    [Fact]
    public void ABasicRowForAnAnimeWithNoStudioHoldsAnEmptyList()
    {
        var node = ListNode();
        node.Studios = [];

        var row = node.ToBasicAnimeMetadata(DateTimeOffset.UtcNow);

        Assert.NotNull(row.Studios);
        Assert.Empty(row.Studios);
    }

    [Fact]
    public void PicturesPresentNodeStoresLargeInMalOrderAndStampsTimestamp()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T" };
        var now = DateTimeOffset.UtcNow;

        var node = NodeWithMainPicture("https://mal/main.jpg");
        node.Pictures =
        [
            new MalMainPicture { Large = "https://mal/p1-large.jpg", Medium = "https://mal/p1-medium.jpg" },
            new MalMainPicture { Medium = "https://mal/p2-medium.jpg" },
        ];
        node.ApplyTo(anime, now);

        Assert.Equal(["https://mal/p1-large.jpg", "https://mal/p2-medium.jpg"], anime.PictureUrls);
        Assert.Equal(now, anime.PicturesSyncedAt);
    }

    // --- ToBasicAnimeMetadata (first-run setup's list read) ---

    private static MalAnimeNode ListNode() => new()
    {
        Id = 5114,
        Title = "Fullmetal Alchemist: Brotherhood",
        AlternativeTitles = new MalAlternativeTitles { En = "Fullmetal Alchemist: Brotherhood" },
        MainPicture = new MalMainPicture { Medium = "https://img/m.jpg", Large = "https://img/l.jpg" },
        Mean = 9.1,
        MediaType = "tv",
        Status = "finished_airing",
        NumEpisodes = 64,
        StartDate = "2009-04-05",
        EndDate = "2010-07-04",
        Studios = [new MalStudio { Id = 4, Name = "Bones" }],
        Broadcast = new MalBroadcast { DayOfTheWeek = "sunday", StartTime = "17:00" },
        Popularity = 3,
        Rank = 1,
        Rating = "r",
        Genres = [new MalGenre { Id = 1, Name = "Action" }, new MalGenre { Id = 2, Name = "Adventure" }],
        Synopsis = "Two brothers...",
        AverageEpisodeDuration = 1440,
        Source = "manga",
    };

    [Fact]
    public void ABasicRowCarriesEveryFieldTheListResponseHolds()
    {
        var now = new DateTimeOffset(2026, 9, 29, 12, 0, 0, TimeSpan.Zero);

        var row = ListNode().ToBasicAnimeMetadata(now);

        Assert.Equal(5114, row.Id);
        Assert.Equal("Fullmetal Alchemist: Brotherhood", row.Title);
        Assert.Equal("Fullmetal Alchemist: Brotherhood", row.EnglishTitle);
        Assert.Equal("https://img/l.jpg", row.MalPictureUrl);
        Assert.Equal("tv", row.MediaType);
        Assert.Equal(9.1, row.MalScore);
        Assert.Equal(64, row.TotalEpisodes);
        Assert.Equal("finished_airing", row.AiringStatus);
        Assert.Equal(new DateOnly(2009, 4, 5), row.AiredFrom);
        Assert.Equal(new DateOnly(2010, 7, 4), row.AiredTo);
        Assert.Equal(DayOfWeek.Sunday, MalMappingExtensions.ParseMalDayOfWeek(row.BroadcastDayOfWeek));
        Assert.Equal(new TimeOnly(17, 0), row.BroadcastTime);
        Assert.Equal(["Bones"], row.Studios);
        Assert.Equal(["Action", "Adventure"], row.Genres);
        Assert.Equal("Two brothers...", row.Synopsis);
        Assert.Equal(1440, row.AverageEpisodeDurationSeconds);
        Assert.Equal("manga", row.Source);
    }

    [Fact]
    public void ABasicRowCountsAsNeverFullyFetchedSoTheDetailsStepStillTakesIt()
    {
        var row = ListNode().ToBasicAnimeMetadata(DateTimeOffset.UtcNow);

        Assert.Equal(default, row.LastSyncedAt);
        Assert.Null(row.LastRefreshFailedAt);
        Assert.Null(row.PicturesSyncedAt);
        Assert.Empty(row.RelatedAnime);
    }

    [Fact]
    public void ABasicRowFromASparseNodeLeavesTheMissingFieldsNull()
    {
        var row = new MalAnimeNode { Id = 7, Title = "Sparse" }.ToBasicAnimeMetadata(DateTimeOffset.UtcNow);

        Assert.Null(row.AiringStatus);
        Assert.Null(row.AiredFrom);
        Assert.Null(row.Studios);
        Assert.Null(row.BroadcastTime);
        Assert.Null(row.Genres);
        Assert.Null(row.Synopsis);
        Assert.Null(row.AverageEpisodeDurationSeconds);
        Assert.Null(row.Source);
    }

    // --- ApplyCompareDetailsTo (the compare page's fetch, add-compare-stats design.md D5) ---

    [Fact]
    public void CompareDetailsWriteTheGenresAndStudiosInMalOrderAndTheLengthAndPremiereDate()
    {
        var node = new MalAnimeNode
        {
            Id = 1,
            Title = "T",
            Genres = [new MalGenre { Id = 2, Name = "Adventure" }, new MalGenre { Id = 8, Name = "Drama" }, new MalGenre { Id = 27, Name = "Shounen" }],
            Studios = [new MalStudio { Id = 11, Name = "Madhouse" }, new MalStudio { Id = 99, Name = " " }, new MalStudio { Id = 12, Name = "Studio B" }],
            AverageEpisodeDuration = 1440,
            StartDate = "2023-09-29",
        };
        var target = new AnimeMetadata { Id = 1, Title = "T" };

        node.ApplyCompareDetailsTo(target);

        Assert.Equal(["Adventure", "Drama", "Shounen"], target.Genres);
        Assert.Equal(["Madhouse", "Studio B"], target.Studios); // a blank name skipped, as a full fetch skips it
        Assert.Equal(1440, target.AverageEpisodeDurationSeconds);
        Assert.Equal(new DateOnly(2023, 9, 29), target.AiredFrom);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompareDetailsWriteEmptyListsWhenTheNodeHoldsNoGenresOrStudios(bool fieldsLeftOut)
    {
        var node = new MalAnimeNode
        {
            Id = 1,
            Title = "T",
            Genres = fieldsLeftOut ? null : [],
            Studios = fieldsLeftOut ? null : [],
        };
        var target = new AnimeMetadata { Id = 1, Title = "T" };

        node.ApplyCompareDetailsTo(target);

        Assert.NotNull(target.Genres);
        Assert.Empty(target.Genres);
        Assert.NotNull(target.Studios);
        Assert.Empty(target.Studios);
        Assert.Null(target.AverageEpisodeDurationSeconds);
        Assert.Null(target.AiredFrom);
    }

    [Fact]
    public void CompareDetailsKeepAStoredEpisodeLengthAndPremiereDate()
    {
        var node = new MalAnimeNode { Id = 1, Title = "T", AverageEpisodeDuration = 1440, StartDate = "2023-09-29" };
        var target = new AnimeMetadata { Id = 1, Title = "T", AverageEpisodeDurationSeconds = 1420, AiredFrom = new DateOnly(2023, 9, 28) };

        node.ApplyCompareDetailsTo(target);

        Assert.Equal(1420, target.AverageEpisodeDurationSeconds);
        Assert.Equal(new DateOnly(2023, 9, 28), target.AiredFrom);
    }

    [Fact]
    public void CompareDetailsChangeNoOtherColumn()
    {
        // Every column distinctive, and a node differing from it in every field: a write of
        // any column but the genres and studios (names and ids) shows. The fixture holds an
        // episode length and a premiere date, so both must be kept too.
        var target = AnimeMetadataFixture.FullyPopulatedAnime(7);
        var before = ColumnValues(target);

        EveryFieldNode().ApplyCompareDetailsTo(target);

        var after = ColumnValues(target);
        foreach (var (column, value) in before)
        {
            if (column is nameof(AnimeMetadata.Genres) or nameof(AnimeMetadata.Studios) or nameof(AnimeMetadata.MalStudioIds))
                continue;
            Assert.True(value == after[column], $"{column} was {value} and is now {after[column]}");
        }
        Assert.Equal(["Action"], target.Genres);
        Assert.Equal(["Bones"], target.Studios);
        Assert.Equal([4], target.MalStudioIds);
        Assert.Empty(target.RelatedAnime);
    }

    // --- MyAnimeList studio ids (add-studio-pages task 1.5, design.md D11) ---

    /// <summary>Runs one of the four writers of an anime's studios over
    /// <paramref name="node"/>: a full fetch, setup's basic row, a listing and the compare
    /// page's fetch. Each writes into a row that already holds studios with ids, except the
    /// basic row, which is new.</summary>
    private static AnimeMetadata WriteWith(string writer, MalAnimeNode node)
    {
        var now = DateTimeOffset.UtcNow;
        AnimeMetadata Stored() => new() { Id = node.Id, Title = "T", Studios = ["Old Studio"], MalStudioIds = [1] };
        switch (writer)
        {
            case "full fetch":
                var full = Stored();
                node.ApplyTo(full, now);
                return full;
            case "basic row":
                return node.ToBasicAnimeMetadata(now);
            case "listing":
                var listed = Stored();
                node.ApplyLeanTo(listed, now);
                return listed;
            case "compare fetch":
                var compared = Stored();
                node.ApplyCompareDetailsTo(compared);
                return compared;
            default:
                throw new ArgumentOutOfRangeException(nameof(writer), writer, null);
        }
    }

    [Theory]
    [InlineData("full fetch")]
    [InlineData("basic row")]
    [InlineData("listing")]
    [InlineData("compare fetch")]
    public void EachWriterKeepsTheStudiosIdsInTheNamesOrder(string writer)
    {
        var node = ListNode();
        node.Studios = [new MalStudio { Id = 569, Name = "MAPPA" }, new MalStudio { Id = 200, Name = "Tezuka Productions" }];

        var row = WriteWith(writer, node);

        Assert.Equal(["MAPPA", "Tezuka Productions"], row.Studios);
        Assert.Equal([569, 200], row.MalStudioIds);
        Assert.Equal(569, MalStudioIdReader.IdOf(row.Studios, row.MalStudioIds, "MAPPA"));
        Assert.Equal(200, MalStudioIdReader.IdOf(row.Studios, row.MalStudioIds, "Tezuka Productions"));
    }

    [Theory]
    [InlineData("full fetch")]
    [InlineData("basic row")]
    [InlineData("listing")]
    [InlineData("compare fetch")]
    public void EachWriterDropsABlankNamesIdWithItSoTheListsStayAligned(string writer)
    {
        var node = ListNode();
        node.Studios =
        [
            new MalStudio { Id = 11, Name = "Madhouse" },
            new MalStudio { Id = 99, Name = " " },
            new MalStudio { Id = 12, Name = "Studio B" },
        ];

        var row = WriteWith(writer, node);

        Assert.Equal(["Madhouse", "Studio B"], row.Studios);
        Assert.Equal([11, 12], row.MalStudioIds);
        Assert.Equal(12, MalStudioIdReader.IdOf(row.Studios, row.MalStudioIds, "Studio B"));
    }

    [Theory]
    [InlineData("full fetch")]
    [InlineData("basic row")]
    [InlineData("listing")]
    [InlineData("compare fetch")]
    public void EachWriterWritesAnEmptyIdListBesideAnEmptyStudioList(string writer)
    {
        var node = ListNode();
        node.Studios = [];

        var row = WriteWith(writer, node);

        Assert.NotNull(row.Studios);
        Assert.Empty(row.Studios);
        Assert.NotNull(row.MalStudioIds);
        Assert.Empty(row.MalStudioIds);
    }

    [Fact]
    public void AListingWithoutStudiosLeavesBothListsAlone()
    {
        List<string> names = ["Bones", "Aniplex"];
        List<int> ids = [4, 6];
        var anime = new AnimeMetadata { Id = 1, Title = "T", Studios = names, MalStudioIds = ids };

        NodeWithMainPicture("https://mal/main.jpg").ApplyLeanTo(anime, DateTimeOffset.UtcNow);

        Assert.Same(names, anime.Studios);
        Assert.Same(ids, anime.MalStudioIds);
        Assert.Equal([4, 6], anime.MalStudioIds);
    }

    [Fact]
    public void ACompareFetchWithoutStudiosWritesEmptyListsForBoth()
    {
        var anime = new AnimeMetadata { Id = 1, Title = "T" };

        new MalAnimeNode { Id = 1, Title = "T" }.ApplyCompareDetailsTo(anime);

        Assert.Equal([], anime.Studios!);
        Assert.Equal([], anime.MalStudioIds!);
    }

    [Fact]
    public void TheIdReaderAnswersNoIdForARowWhoseListsDifferInLength()
    {
        Assert.Null(MalStudioIdReader.IdOf(["MAPPA", "Tezuka Productions"], [569], "MAPPA"));
        Assert.Null(MalStudioIdReader.IdOf(["MAPPA"], [569, 200], "MAPPA"));
        Assert.Null(MalStudioIdReader.IdOf(["MAPPA"], [], "MAPPA"));
        Assert.Equal(569, MalStudioIdReader.IdOf(["MAPPA"], [569], "MAPPA"));
    }

    [Fact]
    public void TheIdReaderAnswersNoIdForARowStoredBeforeIdsWereKept()
    {
        Assert.Null(MalStudioIdReader.IdOf(["MAPPA"], null, "MAPPA"));
        Assert.Null(MalStudioIdReader.IdOf(null, null, "MAPPA"));
    }

    [Fact]
    public void TheIdReaderMatchesTheNameExactly()
    {
        List<string> names = ["Studio Deen", "Studio Pierrot"];
        List<int> ids = [37, 1];

        Assert.Equal(37, MalStudioIdReader.IdOf(names, ids, "Studio Deen"));
        Assert.Null(MalStudioIdReader.IdOf(names, ids, "Studio DEEN"));
        Assert.Null(MalStudioIdReader.IdOf(names, ids, "Pierrot"));
        Assert.Null(MalStudioIdReader.IdOf(names, ids, "Madhouse"));
    }

    /// <summary>Every field set, each to a value no column of
    /// <see cref="AnimeMetadataFixture.FullyPopulatedAnime"/> holds.</summary>
    private static MalAnimeNode EveryFieldNode() => new()
    {
        Id = 7,
        Title = "Other title",
        AlternativeTitles = new MalAlternativeTitles { En = "Other English" },
        MainPicture = new MalMainPicture { Medium = "https://img/other-m.jpg", Large = "https://img/other-l.jpg" },
        Mean = 1.5,
        MediaType = "ova",
        Status = "currently_airing",
        NumEpisodes = 99,
        StartDate = "2001-02-03",
        EndDate = "2001-05-06",
        Studios = [new MalStudio { Id = 4, Name = "Bones" }],
        Broadcast = new MalBroadcast { DayOfTheWeek = "sunday", StartTime = "17:00" },
        Popularity = 3,
        Rank = 2,
        Rating = "r",
        Genres = [new MalGenre { Id = 1, Name = "Action" }],
        Synopsis = "Other synopsis",
        Background = "Other background",
        AverageEpisodeDuration = 600,
        Source = "original",
        Pictures = [new MalMainPicture { Large = "https://img/p1.jpg" }],
        RelatedAnime = [new MalRelatedAnimeEdge { Node = new MalAnimeNode { Id = 9, Title = "Related" }, RelationType = "sequel" }],
    };

    private static Dictionary<string, string> ColumnValues(AnimeMetadata anime) =>
        AnimeMetadataFixture.CheckedProperties.ToDictionary(p => p.Name, p => JsonSerializer.Serialize(p.GetValue(anime)));
}
