using AnimeTracker.Api.Services.AppVersion;
using static AnimeTracker.Api.Tests.Services.AppVersion.UpdateCheckTestKit;

namespace AnimeTracker.Api.Tests.Services.AppVersion;

// app-version spec, "Newer is decided by number", "What the check found is kept", "The
// version's link leads to its release on GitHub" and "The notice for a version can be
// reported as seen" (add-update-notice design D7, D8): the read and the seen report,
// over the InMemory context. Neither may reach GitHub: the client fails the test if it
// is called.
public class UpdateCheckServiceReadTests
{
    // --- Newer or not ---

    [Fact]
    public async Task AHigherStoredVersionIsNewer()
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.3.0", "v1.3.0", Start);

        var read = await CreateService(db, current: "1.2.0").ReadAsync();

        Assert.Equal("1.2.0", read.Current);
        Assert.NotNull(read.Newer);
        Assert.Equal("1.3.0", read.Newer.Version);
    }

    [Fact]
    public async Task TheSameVersionIsNotNewer()
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.3.0", "v1.3.0", Start);

        var read = await CreateService(db, current: "1.3.0").ReadAsync();

        Assert.Equal("1.3.0", read.Current);
        Assert.Null(read.Newer);
    }

    [Fact]
    public async Task ABuildAheadOfTheLatestReleaseHasNone()
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.3.0", "v1.3.0", Start);

        var read = await CreateService(db, current: "1.4.0").ReadAsync();

        Assert.Equal("1.4.0", read.Current);
        Assert.Null(read.Newer);
    }

    [Fact]
    public async Task NumbersCompareAsNumbers()
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.10.0", "v1.10.0", Start);

        Assert.Equal("1.10.0", (await CreateService(db, current: "1.9.0").ReadAsync()).Newer?.Version);
    }

    [Fact]
    public async Task WithNoRunningVersionThereIsNeverANewerOne()
    {
        using var db = CreateDb();
        await SeedAsync(db, "9.9.0", "v9.9.0", Start);

        var read = await CreateService(db, current: null).ReadAsync();

        Assert.Null(read.Current);
        Assert.Null(read.Newer);
    }

    [Fact]
    public async Task WithNoRecordOrNoReleaseThereIsNone()
    {
        using var db = CreateDb();
        var service = CreateService(db, current: "1.2.0");

        Assert.Equal(new AppVersionDto("1.2.0", null), await service.ReadAsync());

        await SeedAsync(db, null, null, Start);
        Assert.Equal(new AppVersionDto("1.2.0", null), await service.ReadAsync());
    }

    [Fact]
    public async Task UpdatingEndsItAtOnce_WithNoNewCheck()
    {
        // The same stored record, read by the app before and after it was rebuilt at
        // 1.3.0: newer is decided on every read, against the version running then.
        using var db = CreateDb();
        await SeedAsync(db, "1.3.0", "v1.3.0", Start);

        Assert.NotNull((await CreateService(db, current: "1.2.0").ReadAsync()).Newer);
        Assert.Null((await CreateService(db, current: "1.3.0").ReadAsync()).Newer);
    }

    // --- The link ---

    [Theory]
    [InlineData("v1.3.0", "https://github.com/PatrickParve/BetterMAL/releases/tag/v1.3.0")]
    [InlineData("1.3.0", "https://github.com/PatrickParve/BetterMAL/releases/tag/1.3.0")]
    [InlineData("V1.3", "https://github.com/PatrickParve/BetterMAL/releases/tag/V1.3")]
    public async Task TheLinkIsBuiltFromTheStoredTag(string tag, string releaseUrl)
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.3.0", tag, Start);

        var read = await CreateService(db, current: "1.2.0").ReadAsync();

        Assert.Equal(releaseUrl, read.Newer!.ReleaseUrl);
    }

    [Fact]
    public void ATagCanOnlyEverBeOnePartOfTheReleasesAddress()
    {
        // Stored tags have parsed as versions, but the link is escaped anyway, so even
        // a hand-edited tag can't leave the repository's releases.
        Assert.Equal(
            "https://github.com/PatrickParve/BetterMAL/releases/tag/..%2F..%2F..%2Fevil%3Fx%3D1",
            UpdateCheckService.ReleaseUrl("../../../evil?x=1"));
    }

    // --- Seen ---

    [Fact]
    public async Task ItIsSeenOnlyWhenTheSeenVersionIsTheStoredOne()
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.3.0", "v1.3.0", Start, seenVersion: "1.3.0");

        Assert.True((await CreateService(db).ReadAsync()).Newer!.Seen);
    }

    [Fact]
    public async Task NothingSeenIsUnseen()
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.3.0", "v1.3.0", Start);

        Assert.False((await CreateService(db).ReadAsync()).Newer!.Seen);
    }

    [Fact]
    public async Task ALaterVersionReadsAsUnseenWithNothingReset()
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.4.0", "v1.4.0", Start, seenVersion: "1.3.0");

        var read = await CreateService(db).ReadAsync();

        Assert.Equal("1.4.0", read.Newer!.Version);
        Assert.False(read.Newer.Seen);
        Assert.Equal("1.3.0", (await StoredAsync(db))!.SeenVersion);
    }

    [Fact]
    public async Task SeenSurvivesARestart()
    {
        var name = Guid.NewGuid().ToString();
        using (var db = CreateDb(name))
        {
            await SeedAsync(db, "1.3.0", "v1.3.0", Start);
            Assert.True(await CreateService(db).MarkSeenAsync("1.3.0"));
        }

        using var restarted = CreateDb(name);

        Assert.True((await CreateService(restarted).ReadAsync()).Newer!.Seen);
    }

    // --- The report ---

    [Fact]
    public async Task AReportForTheStoredVersionRecordsIt()
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.3.0", "v1.3.0", Start);

        Assert.True(await CreateService(db).MarkSeenAsync("1.3.0"));

        var stored = await StoredAsync(db);
        Assert.Equal("1.3.0", stored!.SeenVersion);
        Assert.Equal("1.3.0", stored.LatestVersion);
        Assert.Equal("v1.3.0", stored.LatestTag);
        Assert.Equal(Start, stored.CheckedAt);
    }

    [Fact]
    public async Task AReportForAnOlderVersionRecordsNothing()
    {
        // Sent just before a check found 1.4.0: the notice for 1.4.0 stays unseen.
        using var db = CreateDb();
        await SeedAsync(db, "1.4.0", "v1.4.0", Start, seenVersion: "1.2.0");

        Assert.False(await CreateService(db).MarkSeenAsync("1.3.0"));

        Assert.Equal("1.2.0", (await StoredAsync(db))!.SeenVersion);
        Assert.False((await CreateService(db).ReadAsync()).Newer!.Seen);
    }

    [Theory]
    [InlineData("v1.3.0")] // the tag, not the version
    [InlineData("1.3")]
    [InlineData("")]
    [InlineData("1.4.0")]
    public async Task AReportForAnyOtherTextRecordsNothing(string reported)
    {
        using var db = CreateDb();
        await SeedAsync(db, "1.3.0", "v1.3.0", Start);

        Assert.False(await CreateService(db).MarkSeenAsync(reported));

        Assert.Null((await StoredAsync(db))!.SeenVersion);
    }

    [Fact]
    public async Task AReportWithNoRecordRecordsNothingAndCreatesNone()
    {
        using var db = CreateDb();

        Assert.False(await CreateService(db).MarkSeenAsync("1.3.0"));

        Assert.Null(await StoredAsync(db));
    }

    [Fact]
    public async Task AReportAfterNoReleaseRecordsNothing()
    {
        using var db = CreateDb();
        await SeedAsync(db, null, null, Start);

        Assert.False(await CreateService(db).MarkSeenAsync("1.3.0"));

        Assert.Null((await StoredAsync(db))!.SeenVersion);
    }
}
