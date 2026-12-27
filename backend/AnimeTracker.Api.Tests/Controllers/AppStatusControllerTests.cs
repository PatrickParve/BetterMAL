using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.AppVersion;
using AnimeTracker.Api.Services.Import;
using AnimeTracker.Api.Services.Jobs;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Auth;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Transfer;
using AnimeTracker.Api.Tests.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.Scheduling;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Controllers;

// AppStatusController (design.md D15): one cheap read of every job's state,
// the MyAnimeList connection state and the weekly check's last outcome — the
// in-memory tracker snapshots plus two single-row reads, and never MAL
// itself.
public class AppStatusControllerTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    // The update check is the real service over the same database, running 1.2.0
    // unless a test says otherwise, with a GitHub client that fails the test if it
    // is called: nothing this controller does may reach GitHub.
    private static AppStatusController CreateController(
        AnimeTrackerDbContext db, IMalTokenStore tokenStore, ListImportProgress? listImportProgress = null,
        IUserAnimeEntryRepository? entryRepository = null, SyncNowProgress? syncNowProgress = null,
        UpdateCheckService? updateCheck = null, AppTimeZone? appTimeZone = null) =>
        new(db, tokenStore, entryRepository ?? new FakeUserAnimeEntryRepository(0, 0, null),
            listImportProgress ?? new ListImportProgress(), syncNowProgress ?? new SyncNowProgress(), new ReconcileProgress(),
            new HeldDecisionProgress(), new AiringFullRefreshProgress(), new SeriesBulkBuildProgress(),
            new FakeTransferImportProgressTracker(),
            updateCheck ?? UpdateCheckTestKit.CreateService(db),
            appTimeZone ?? new AppTimeZoneKit(AppTimeZoneKit.Noon).Zone);

    [Fact]
    public async Task TheResponseCarriesEveryJobKeyMalConnectionAndWeeklyCheck()
    {
        using var db = CreateDb();
        var tokenStore = new FakeMalTokenStore(new OAuthToken { AccessToken = "a", RefreshToken = "r", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) });
        var controller = CreateController(db, tokenStore);

        var result = Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None));
        dynamic body = result.Value!;

        Assert.NotNull(body.malConnection);
        Assert.Null(body.weeklyCheck); // no ReconciliationRunLog row exists yet

        Assert.IsType<JobDto>(body.jobs.listImport);
        Assert.IsType<JobDto>(body.jobs.syncNow);
        Assert.IsType<JobDto>(body.jobs.reconcile);
        Assert.IsType<HeldDecisionJobDto>(body.jobs.heldDecision);
        Assert.IsType<JobDto>(body.jobs.airingRefresh);
        Assert.IsType<JobDto>(body.jobs.seriesBuild);
        Assert.IsType<JobDto>(body.jobs.fileImport);
    }

    [Fact]
    public async Task AQuietListImportReadsNotStarted()
    {
        using var db = CreateDb();
        var tokenStore = new FakeMalTokenStore(null);
        var listImportProgress = new ListImportProgress();
        listImportProgress.BeginRun(visibleFromStart: false); // running, but not yet revealed as having work
        var controller = CreateController(db, tokenStore, listImportProgress);

        var result = Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None));
        dynamic body = result.Value!;

        Assert.Equal("NotStarted", (string)body.jobs.listImport.Phase);
    }

    [Fact]
    public async Task ALostTokenRowReadsLostWithLostAt()
    {
        using var db = CreateDb();
        var lostAt = DateTimeOffset.UtcNow.AddHours(-2);
        var tokenStore = new FakeMalTokenStore(new OAuthToken
        {
            AccessToken = "a", RefreshToken = "r", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1), ConnectionLostAt = lostAt,
        });
        var controller = CreateController(db, tokenStore);

        var result = Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None));
        dynamic body = result.Value!;

        Assert.Equal("Lost", (string)body.malConnection.state);
        Assert.Equal(lostAt, (DateTimeOffset)body.malConnection.lostAt);
    }

    [Fact]
    public async Task NoMalClientIsResolvedAndTheTokenStoreFakeThrowsIfAnythingElseIsCalled()
    {
        // AppStatusController never calls MyAnimeList (design.md D15) — it
        // has no IMalClient dependency at all, and its only call into the
        // token store is the plain read below. FakeMalTokenStore's other
        // members throw, so a regression that tried to save or mark the
        // connection lost from this read path would fail loudly.
        var ctorParams = typeof(AppStatusController).GetConstructors().Single().GetParameters();
        Assert.DoesNotContain(ctorParams, p => p.ParameterType == typeof(IMalClient));

        using var db = CreateDb();
        var tokenStore = new FakeMalTokenStore(null);
        var controller = CreateController(db, tokenStore);

        var result = Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None));
        dynamic body = result.Value!;
        Assert.Equal("NotConnected", (string)body.malConnection.state);
    }

    // design.md D1/D15: the sync block comes from the same GetSyncStatusAsync
    // GET api/sync/status used, and outcomeSeen rides every job DTO and the
    // weekly check.
    [Fact]
    public async Task TheResponseCarriesSyncAndOutcomeSeenOnEveryJobAndTheWeeklyCheck()
    {
        using var db = CreateDb();
        db.ReconciliationRunLogs.Add(new ReconciliationRunLog
        {
            LastRunAt = DateTimeOffset.UtcNow, LastRunFailed = true, LastRunError = "boom", LastRunOutcomeSeen = true,
        });
        await db.SaveChangesAsync();
        var tokenStore = new FakeMalTokenStore(null);
        var lastSyncedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        var controller = CreateController(db, tokenStore, entryRepository: new FakeUserAnimeEntryRepository(3, 2, lastSyncedAt));

        var result = Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None));
        dynamic body = result.Value!;

        Assert.Equal(3, (int)body.sync.pendingCount);
        Assert.Equal(2, (int)body.sync.heldCount);
        Assert.Equal(lastSyncedAt, (DateTimeOffset?)body.sync.lastSyncedAt);
        Assert.False((bool)body.sync.diffPending);

        Assert.False(((JobDto)body.jobs.listImport).OutcomeSeen);
        Assert.False(((JobDto)body.jobs.syncNow).OutcomeSeen);
        Assert.False(((JobDto)body.jobs.reconcile).OutcomeSeen);
        Assert.False(((HeldDecisionJobDto)body.jobs.heldDecision).OutcomeSeen);
        Assert.False(((JobDto)body.jobs.airingRefresh).OutcomeSeen);
        Assert.False(((JobDto)body.jobs.seriesBuild).OutcomeSeen);
        Assert.False(((JobDto)body.jobs.fileImport).OutcomeSeen);

        Assert.True((bool)body.weeklyCheck.outcomeSeen);
    }

    [Fact]
    public async Task DiffPendingIsTrueOnlyWhileAPendingReconciliationDiffRowExists()
    {
        using var db = CreateDb();
        var controller = CreateController(db, new FakeMalTokenStore(null));

        var beforeResult = Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None));
        dynamic before = beforeResult.Value!;
        Assert.False((bool)before.sync.diffPending);

        db.PendingReconciliationDiffs.Add(new PendingReconciliationDiff { ComputedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();

        var afterResult = Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None));
        dynamic after = afterResult.Value!;
        Assert.True((bool)after.sync.diffPending);
    }

    [Fact]
    public async Task MarkSeenMarksANamedJobsOutcome()
    {
        using var db = CreateDb();
        var syncNowProgress = new SyncNowProgress();
        syncNowProgress.TryBegin();
        syncNowProgress.Complete();
        var finishedAt = syncNowProgress.Snapshot.FinishedAt!.Value;
        var controller = CreateController(db, new FakeMalTokenStore(null), syncNowProgress: syncNowProgress);

        var result = await controller.MarkSeen(new AppStatusSeenRequest([new AppStatusSeenJob("syncNow", finishedAt)], null), CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.True(syncNowProgress.Snapshot.OutcomeSeen);
    }

    [Fact]
    public async Task MarkSeenWithAStaleFinishedAtMarksNothingAndStillAnswers204()
    {
        using var db = CreateDb();
        var syncNowProgress = new SyncNowProgress();
        syncNowProgress.TryBegin();
        syncNowProgress.Complete();
        var controller = CreateController(db, new FakeMalTokenStore(null), syncNowProgress: syncNowProgress);

        var result = await controller.MarkSeen(
            new AppStatusSeenRequest([new AppStatusSeenJob("syncNow", DateTimeOffset.UtcNow.AddMinutes(-5))], null), CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.False(syncNowProgress.Snapshot.OutcomeSeen);
    }

    [Fact]
    public async Task MarkSeenWithAnUnknownNameAnswers400()
    {
        using var db = CreateDb();
        var controller = CreateController(db, new FakeMalTokenStore(null));

        var result = await controller.MarkSeen(
            new AppStatusSeenRequest([new AppStatusSeenJob("notARealJob", DateTimeOffset.UtcNow)], null), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task MarkSeenMarksTheWeeklyCheckOnlyOnAMatchingLastRunAt()
    {
        using var db = CreateDb();
        var lastRunAt = DateTimeOffset.UtcNow;
        db.ReconciliationRunLogs.Add(new ReconciliationRunLog { LastRunAt = lastRunAt, LastRunFailed = true, LastRunError = "boom" });
        await db.SaveChangesAsync();
        var controller = CreateController(db, new FakeMalTokenStore(null));

        await controller.MarkSeen(new AppStatusSeenRequest(null, lastRunAt.AddMinutes(-1)), CancellationToken.None); // stale
        Assert.False((await db.ReconciliationRunLogs.AsNoTracking().FirstAsync()).LastRunOutcomeSeen);

        await controller.MarkSeen(new AppStatusSeenRequest(null, lastRunAt), CancellationToken.None); // matches
        Assert.True((await db.ReconciliationRunLogs.AsNoTracking().FirstAsync()).LastRunOutcomeSeen);
    }

    // --- The version state (add-update-notice design D7) ---

    // What the browser receives: the body as ASP.NET Core writes it, with its web
    // defaults and Program.cs's enum converter.
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static async Task<JsonElement> ReadJsonAsync(AppStatusController controller)
    {
        var result = Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None));
        return JsonDocument.Parse(JsonSerializer.Serialize(result.Value, WireJson)).RootElement.Clone();
    }

    [Fact]
    public async Task TheReadCarriesTheRunningVersionAndTheNewerOneByTheirJsonNames()
    {
        using var db = CreateDb();
        await UpdateCheckTestKit.SeedAsync(db, "1.3.0", "v1.3.0", DateTimeOffset.UtcNow);
        var controller = CreateController(db, new FakeMalTokenStore(null)); // running 1.2.0

        var appVersion = (await ReadJsonAsync(controller)).GetProperty("appVersion");

        Assert.Equal(["current", "newer"], appVersion.EnumerateObject().Select(p => p.Name));
        Assert.Equal("1.2.0", appVersion.GetProperty("current").GetString());
        var newer = appVersion.GetProperty("newer");
        Assert.Equal(["version", "releaseUrl", "seen"], newer.EnumerateObject().Select(p => p.Name));
        Assert.Equal("1.3.0", newer.GetProperty("version").GetString());
        Assert.Equal("https://github.com/PatrickParve/BetterMAL/releases/tag/v1.3.0", newer.GetProperty("releaseUrl").GetString());
        Assert.False(newer.GetProperty("seen").GetBoolean());
    }

    [Fact]
    public async Task ASeenVersionReadsAsSeen()
    {
        using var db = CreateDb();
        await UpdateCheckTestKit.SeedAsync(db, "1.3.0", "v1.3.0", DateTimeOffset.UtcNow, seenVersion: "1.3.0");
        var controller = CreateController(db, new FakeMalTokenStore(null));

        var newer = (await ReadJsonAsync(controller)).GetProperty("appVersion").GetProperty("newer");

        Assert.True(newer.GetProperty("seen").GetBoolean());
    }

    [Theory]
    [InlineData(null)]     // no record yet
    [InlineData("1.2.0")]  // the version running
    [InlineData("1.1.0")]  // older than it
    public async Task WithNoNewerVersionNewerIsNull(string? stored)
    {
        using var db = CreateDb();
        if (stored is not null)
            await UpdateCheckTestKit.SeedAsync(db, stored, $"v{stored}", DateTimeOffset.UtcNow);
        var controller = CreateController(db, new FakeMalTokenStore(null));

        var appVersion = (await ReadJsonAsync(controller)).GetProperty("appVersion");

        Assert.Equal("1.2.0", appVersion.GetProperty("current").GetString());
        Assert.Equal(JsonValueKind.Null, appVersion.GetProperty("newer").ValueKind);
    }

    [Fact]
    public async Task WithNoRunningVersionCurrentAndNewerAreNull()
    {
        using var db = CreateDb();
        await UpdateCheckTestKit.SeedAsync(db, "9.9.0", "v9.9.0", DateTimeOffset.UtcNow);
        var controller = CreateController(db, new FakeMalTokenStore(null), updateCheck: UpdateCheckTestKit.CreateService(db, current: null));

        var appVersion = (await ReadJsonAsync(controller)).GetProperty("appVersion");

        Assert.Equal(JsonValueKind.Null, appVersion.GetProperty("current").ValueKind);
        Assert.Equal(JsonValueKind.Null, appVersion.GetProperty("newer").ValueKind);
    }

    [Fact]
    public async Task TheReadMakesNoOutsideCall_EvenWithACheckLongOverdue()
    {
        using var db = CreateDb();
        await UpdateCheckTestKit.SeedAsync(db, "1.3.0", "v1.3.0", DateTimeOffset.UtcNow.AddDays(-3));
        var gitHub = new FakeReleaseClient { FailIfCalled = true };
        var controller = CreateController(db, new FakeMalTokenStore(null), updateCheck: UpdateCheckTestKit.CreateService(db, gitHub));

        var appVersion = (await ReadJsonAsync(controller)).GetProperty("appVersion");

        Assert.Equal("1.3.0", appVersion.GetProperty("newer").GetProperty("version").GetString());
        Assert.Equal(0, gitHub.Calls);
    }

    [Fact]
    public async Task AReportOfTheStoredVersionRecordsIt()
    {
        using var db = CreateDb();
        await UpdateCheckTestKit.SeedAsync(db, "1.3.0", "v1.3.0", DateTimeOffset.UtcNow);
        var controller = CreateController(db, new FakeMalTokenStore(null));

        var result = await controller.MarkSeen(new AppStatusSeenRequest(null, null, "1.3.0"), CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("1.3.0", (await UpdateCheckTestKit.StoredAsync(db))!.SeenVersion);
        Assert.True((await ReadJsonAsync(controller)).GetProperty("appVersion").GetProperty("newer").GetProperty("seen").GetBoolean());
    }

    [Theory]
    [InlineData("1.2.0")]
    [InlineData("1.4.0")]
    [InlineData("v1.3.0")]
    public async Task AReportOfAnotherVersionRecordsNothingAndStillAnswers204(string reported)
    {
        using var db = CreateDb();
        await UpdateCheckTestKit.SeedAsync(db, "1.3.0", "v1.3.0", DateTimeOffset.UtcNow);
        var controller = CreateController(db, new FakeMalTokenStore(null));

        var result = await controller.MarkSeen(new AppStatusSeenRequest(null, null, reported), CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Null((await UpdateCheckTestKit.StoredAsync(db))!.SeenVersion);
    }

    [Fact]
    public async Task AReportNamingAnUnknownJobIsRefusedAndRecordsNoSeenVersion()
    {
        using var db = CreateDb();
        await UpdateCheckTestKit.SeedAsync(db, "1.3.0", "v1.3.0", DateTimeOffset.UtcNow);
        var controller = CreateController(db, new FakeMalTokenStore(null));

        var result = await controller.MarkSeen(
            new AppStatusSeenRequest([new AppStatusSeenJob("notARealJob", DateTimeOffset.UtcNow)], null, "1.3.0"), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Null((await UpdateCheckTestKit.StoredAsync(db))!.SeenVersion);
    }

    [Fact]
    public async Task AReportOfAJobAndTheVersionRecordsBoth()
    {
        using var db = CreateDb();
        await UpdateCheckTestKit.SeedAsync(db, "1.3.0", "v1.3.0", DateTimeOffset.UtcNow);
        var syncNowProgress = new SyncNowProgress();
        syncNowProgress.TryBegin();
        syncNowProgress.Complete();
        var controller = CreateController(db, new FakeMalTokenStore(null), syncNowProgress: syncNowProgress);

        var result = await controller.MarkSeen(
            new AppStatusSeenRequest([new AppStatusSeenJob("syncNow", syncNowProgress.Snapshot.FinishedAt!.Value)], null, "1.3.0"),
            CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.True(syncNowProgress.Snapshot.OutcomeSeen);
        Assert.Equal("1.3.0", (await UpdateCheckTestKit.StoredAsync(db))!.SeenVersion);
    }

    [Fact]
    public void TheReportsVersionTravelsAsUpdateVersion()
    {
        var withVersion = JsonSerializer.Deserialize<AppStatusSeenRequest>("""{"updateVersion":"1.3.0"}""", WireJson);
        var without = JsonSerializer.Deserialize<AppStatusSeenRequest>("""{"weeklyCheckLastRunAt":null}""", WireJson);

        Assert.Equal("1.3.0", withVersion!.UpdateVersion);
        Assert.Null(without!.UpdateVersion);
    }

    // --- The time zone and today (add-time-zone-setting-and-fix-dates design D6) ---

    [Fact]
    public async Task TheReadCarriesTheTimeZoneAndTodayWhichMovesOnAtMidnight()
    {
        using var db = CreateDb();
        var kit = new AppTimeZoneKit(AppTimeZoneKit.Utc("2026-12-27T23:59+02:00"));
        var controller = CreateController(db, new FakeMalTokenStore(null), appTimeZone: kit.Zone);

        Assert.Equal(
            """{"saved":false,"zones":[{"zone":"Europe/Helsinki","from":null}],"today":"2026-12-27"}""",
            (await ReadJsonAsync(controller)).GetProperty("time").GetRawText());

        await kit.Zone.SaveFirstAsync("Europe/Helsinki");
        kit.Clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(
            """{"saved":true,"zones":[{"zone":"Europe/Helsinki","from":null}],"today":"2026-12-28"}""",
            (await ReadJsonAsync(controller)).GetProperty("time").GetRawText());
    }

    private sealed class FakeMalTokenStore(OAuthToken? token) : IMalTokenStore
    {
        public Task<OAuthToken?> GetAsync(CancellationToken ct = default) => Task.FromResult(token);
        public Task SaveAsync(string accessToken, string refreshToken, DateTimeOffset expiresAt, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task MarkConnectionLostAsync(DateTimeOffset at, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeUserAnimeEntryRepository(int pendingCount, int heldCount, DateTimeOffset? lastSyncedAt) : IUserAnimeEntryRepository
    {
        public Task<UserAnimeEntry?> GetByAnimeIdAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<UserAnimeEntry>> GetAllAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(int PendingCount, int HeldCount, DateTimeOffset? LastSyncedAt)> GetSyncStatusAsync(CancellationToken ct = default) =>
            Task.FromResult((pendingCount, heldCount, lastSyncedAt));
    }

    private sealed class FakeTransferImportProgressTracker : ITransferImportProgressTracker
    {
        public TransferImportStatusSnapshot Snapshot { get; } = new(TransferImportPhase.NotStarted, 0, 0, null, null, null, null);
        public void MarkPending(string? deviceName, DateTimeOffset exportedAt) => throw new NotImplementedException();
        public void Start(int total) => throw new NotImplementedException();
        public void AddToTotal(int n) => throw new NotImplementedException();
        public void ReportProgress(int done) => throw new NotImplementedException();
        public void Complete(TransferImportReport report) => throw new NotImplementedException();
        public void Fail(string reason) => throw new NotImplementedException();
        public void MarkOutcomeSeen(DateTimeOffset finishedAt) => throw new NotImplementedException();
        public void Dismiss(DateTimeOffset finishedAt) => throw new NotImplementedException();
        public JobSnapshot ToJobSnapshot() => new(JobPhase.NotStarted, 0, null, null, null, null);
    }
}
