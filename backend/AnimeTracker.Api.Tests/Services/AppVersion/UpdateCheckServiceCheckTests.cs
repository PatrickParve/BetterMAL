using AnimeTracker.Api.Data;
using AnimeTracker.Api.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.IdMapping;
using static AnimeTracker.Api.Tests.Services.AppVersion.UpdateCheckTestKit;

namespace AnimeTracker.Api.Tests.Services.AppVersion;

// app-version spec, "The app checks GitHub about once a day", "What the check found is
// kept" and "A failed check changes nothing and says nothing" (add-update-notice design
// D4, D5, D6): CheckIfDueAsync over the InMemory context, a fake release client, a
// clock that moves only when told, and a recording logger.
public class UpdateCheckServiceCheckTests
{
    private sealed class Fixture
    {
        public AnimeTrackerDbContext Db { get; } = CreateDb();
        public FakeReleaseClient Client { get; } = new();
        public CapturingLogger<UpdateCheckService> Logger { get; } = new();
        public SettableClock Clock { get; } = new(Start);

        public UpdateCheckService Service(string? current = "1.2.0") =>
            CreateService(Db, Client, current, Logger, Clock);

        public Task<UpdateCheckOutcome> CheckAsync() => Service().CheckIfDueAsync();
    }

    // --- Due or not ---

    [Fact]
    public async Task WithNoRecordACheckIsDue()
    {
        var f = new Fixture();
        f.Client.Answer("v1.2.0");

        Assert.Equal(UpdateCheckOutcome.Found, await f.CheckAsync());
        Assert.Equal(1, f.Client.Calls);
    }

    [Theory]
    [InlineData(2 * 60)]       // checked two hours ago
    [InlineData(23 * 60 + 59)] // a minute short of a day
    [InlineData(0)]            // just now
    public async Task ACheckThatSucceededWithinADayIsNotDueAndMakesNoCall(int minutesAgo)
    {
        var f = new Fixture();
        await SeedAsync(f.Db, "1.3.0", "v1.3.0", Start.AddMinutes(-minutesAgo));

        Assert.Equal(UpdateCheckOutcome.NotDue, await f.CheckAsync());
        Assert.Equal(0, f.Client.Calls);
    }

    [Theory]
    [InlineData(24 * 60)]      // exactly a day
    [InlineData(24 * 60 + 1)]
    [InlineData(30 * 24 * 60)]
    public async Task ACheckThatSucceededADayOrMoreAgoIsDue(int minutesAgo)
    {
        var f = new Fixture();
        await SeedAsync(f.Db, "1.3.0", "v1.3.0", Start.AddMinutes(-minutesAgo));
        f.Client.Answer("v1.3.0");

        Assert.Equal(UpdateCheckOutcome.Found, await f.CheckAsync());
        Assert.Equal(1, f.Client.Calls);
    }

    [Fact]
    public async Task ARecordThatWasNeverCheckedIsDue()
    {
        var f = new Fixture();
        await SeedAsync(f.Db, null, null, checkedAt: null);
        f.Client.Answer("v1.3.0");

        Assert.Equal(UpdateCheckOutcome.Found, await f.CheckAsync());
        Assert.Equal(1, f.Client.Calls);
    }

    [Fact]
    public async Task ACheckStampedLaterThanNowIsDue_SoAClockThatWentBackCantHoldItOff()
    {
        var f = new Fixture();
        await SeedAsync(f.Db, "1.3.0", "v1.3.0", Start.AddDays(3));
        f.Client.Answer("v1.3.0");

        Assert.Equal(UpdateCheckOutcome.Found, await f.CheckAsync());
        Assert.Equal(Start, (await StoredAsync(f.Db))!.CheckedAt);
    }

    // --- A release ---

    [Fact]
    public async Task TheFirstSuccessCreatesTheRecordWithTheNormalisedVersionTheTagAndTheTime()
    {
        var f = new Fixture();
        f.Client.Answer("v1.3");

        await f.CheckAsync();

        var stored = await StoredAsync(f.Db);
        Assert.NotNull(stored);
        Assert.Equal(UpdateCheckService.StateId, stored.Id);
        Assert.Equal("1.3.0", stored.LatestVersion);
        Assert.Equal("v1.3", stored.LatestTag);
        Assert.Equal(Start, stored.CheckedAt);
        Assert.Null(stored.SeenVersion);
    }

    [Fact]
    public async Task ALaterSuccessReplacesWhatWasFound()
    {
        var f = new Fixture();
        await SeedAsync(f.Db, "1.3.0", "v1.3.0", Start.AddDays(-2));
        f.Client.Answer("v1.4.0");

        await f.CheckAsync();

        var stored = await StoredAsync(f.Db);
        Assert.Equal("1.4.0", stored!.LatestVersion);
        Assert.Equal("v1.4.0", stored.LatestTag);
        Assert.Equal(Start, stored.CheckedAt);
        Assert.Single(f.Db.UpdateCheckStates);
    }

    [Fact]
    public async Task FindingTheSameVersionAgainKeepsItSeen()
    {
        var f = new Fixture();
        await SeedAsync(f.Db, "1.3.0", "v1.3.0", Start.AddDays(-2), seenVersion: "1.3.0");
        f.Client.Answer("v1.3.0");

        await f.CheckAsync();

        var stored = await StoredAsync(f.Db);
        Assert.Equal("1.3.0", stored!.SeenVersion);
        Assert.Equal(Start, stored.CheckedAt);
    }

    [Fact]
    public async Task FindingALaterVersionResetsNothing_ItIsUnseenBecauseItDiffers()
    {
        var f = new Fixture();
        await SeedAsync(f.Db, "1.3.0", "v1.3.0", Start.AddDays(-2), seenVersion: "1.3.0");
        f.Client.Answer("v1.4.0");

        await f.CheckAsync();

        var stored = await StoredAsync(f.Db);
        Assert.Equal("1.4.0", stored!.LatestVersion);
        Assert.Equal("1.3.0", stored.SeenVersion);
    }

    [Fact]
    public async Task ASuccessIsLoggedAtInformationNamingTheVersions()
    {
        var f = new Fixture();
        f.Client.Answer("v1.3.0");

        await f.CheckAsync();

        var line = Assert.Single(f.Logger.Lines);
        Assert.StartsWith("Information: ", line);
        Assert.Contains("1.3.0", line);
        Assert.Contains("1.2.0", line);
    }

    // --- No release ---

    [Fact]
    public async Task NoReleaseClearsTheVersionAndTheTagAndStampsTheCheck()
    {
        var f = new Fixture();
        await SeedAsync(f.Db, "1.3.0", "v1.3.0", Start.AddDays(-2), seenVersion: "1.3.0");
        f.Client.Answer(null);

        Assert.Equal(UpdateCheckOutcome.NoRelease, await f.CheckAsync());

        var stored = await StoredAsync(f.Db);
        Assert.Null(stored!.LatestVersion);
        Assert.Null(stored.LatestTag);
        Assert.Equal(Start, stored.CheckedAt);
    }

    [Fact]
    public async Task NoReleaseOnAFirstStartCreatesAStampedRecordSoTheNextTickIsNotDue()
    {
        var f = new Fixture();
        f.Client.Answer(null);

        await f.CheckAsync();
        f.Clock.Advance(TimeSpan.FromHours(1));
        await f.CheckAsync();

        var stored = await StoredAsync(f.Db);
        Assert.Null(stored!.LatestVersion);
        Assert.Equal(Start, stored.CheckedAt);
        Assert.Equal(1, f.Client.Calls);
    }

    [Fact]
    public async Task NoReleaseIsLoggedAtInformation()
    {
        var f = new Fixture();
        f.Client.Answer(null);

        await f.CheckAsync();

        var line = Assert.Single(f.Logger.Lines);
        Assert.StartsWith("Information: ", line);
        Assert.Contains("no published release", line);
    }

    // --- A failure ---

    public static TheoryData<string> Failures => new() { "github", "transport", "timeout", "not a version" };

    private static void Fail(FakeReleaseClient client, string failure)
    {
        switch (failure)
        {
            case "github":
                client.Throw(new GitHubReleaseException("GitHub answered with HTTP 429."));
                break;
            case "transport":
                client.Throw(new HttpRequestException("Connection refused (api.github.com:443)"));
                break;
            case "timeout":
                client.Throw(new TaskCanceledException(
                    "The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing.", new TimeoutException()));
                break;
            case "not a version":
                client.Answer("spring-update");
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AFailureChangesNoColumn_TheTimeOfTheLastCheckIncluded(string failure)
    {
        var f = new Fixture();
        var checkedAt = Start.AddDays(-2);
        await SeedAsync(f.Db, "1.3.0", "v1.3.0", checkedAt, seenVersion: "1.3.0");
        Fail(f.Client, failure);

        Assert.Equal(UpdateCheckOutcome.Failed, await f.CheckAsync());

        var stored = await StoredAsync(f.Db);
        Assert.Equal("1.3.0", stored!.LatestVersion);
        Assert.Equal("v1.3.0", stored.LatestTag);
        Assert.Equal(checkedAt, stored.CheckedAt);
        Assert.Equal("1.3.0", stored.SeenVersion);
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AFailureOnAFirstStartCreatesNoRecord(string failure)
    {
        var f = new Fixture();
        Fail(f.Client, failure);

        await f.CheckAsync();

        Assert.Null(await StoredAsync(f.Db));
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AfterAFailureTheNextTickIsDueAgain(string failure)
    {
        var f = new Fixture();
        await SeedAsync(f.Db, "1.3.0", "v1.3.0", Start.AddDays(-2));
        Fail(f.Client, failure);
        await f.CheckAsync();

        f.Clock.Advance(TimeSpan.FromHours(1));
        f.Client.Answer("v1.3.0");

        Assert.Equal(UpdateCheckOutcome.Found, await f.CheckAsync());
        Assert.Equal(2, f.Client.Calls);
        Assert.Equal(Start.AddHours(1), (await StoredAsync(f.Db))!.CheckedAt);
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AFailureIsLoggedAsAWarning(string failure)
    {
        var f = new Fixture();
        Fail(f.Client, failure);

        await f.CheckAsync();

        var line = Assert.Single(f.Logger.Lines);
        Assert.StartsWith("Warning: ", line);
        Assert.Contains("failed", line);
    }

    [Fact]
    public async Task ATagThatIsNotAVersionIsNamedInTheWarning()
    {
        var f = new Fixture();
        f.Client.Answer("spring-update");

        await f.CheckAsync();

        Assert.Contains("spring-update", Assert.Single(f.Logger.Lines));
    }

    [Fact]
    public async Task AFailureNamesItsCauseAndNothingElse()
    {
        var f = new Fixture();
        f.Client.Throw(new GitHubReleaseException("GitHub answered with HTTP 403."));

        await f.CheckAsync();

        var line = Assert.Single(f.Logger.Lines);
        Assert.Contains("GitHubReleaseException", line);
        Assert.Contains("HTTP 403", line);
    }

    [Fact]
    public async Task TheCallersOwnCancellationIsLetThroughAndIsNotAFailure()
    {
        // Cancelled while GitHub is being asked, as a shutdown would: unlike a
        // timeout, it ends the check rather than being logged as a failed one.
        var f = new Fixture();
        using var cts = new CancellationTokenSource();
        f.Client.Do(() =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service().CheckIfDueAsync(cts.Token));
        Assert.Empty(f.Logger.Lines);
        Assert.Null(await StoredAsync(f.Db));
    }
}
