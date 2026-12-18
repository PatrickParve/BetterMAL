using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Tests.Services.Profile;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Profile.ActivityDeletionKit;

namespace AnimeTracker.Api.Tests.Controllers;

// ProfileController's POST /api/profile/activity/delete (delete-edit-history-logs design D4,
// tasks.md 2.3), through the real ProfileService and deletion service over a store. The answer is
// written with the JSON options the controller pipeline uses (Program.cs: the web defaults, so
// camelCase, plus the string enum converter), so the names the frontend reads are pinned. The
// cross-site guard is a middleware over every mutation under /api, so its answer for this route is
// driven directly, as CrossSiteRequestGuardTests drives it.
public class ProfileControllerDeleteActivityTests
{
    private static readonly JsonSerializerOptions PipelineJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly DateTimeOffset T0 = new(2026, 8, 14, 20, 0, 0, TimeSpan.Zero);

    private const string Route = "/api/profile/activity/delete";

    private static ProfileController CreateController(AnimeTrackerDbContext db, IActivityLogDeletionService? deletion = null) =>
        new(ProfileOver(db), new NoWatchingDays(), deletion ?? new ActivityLogDeletionService(db));

    // Two episodes of one anime, which read as one run, and a score of another.
    private static async Task<List<ActivityLog>> SeedAsync(AnimeTrackerDbContext db)
    {
        await SeedAnimeAsync(db, 1, 2);
        List<ActivityLog> rows =
        [
            Episode(1, Now.AddMinutes(-30), 0, 1),
            Episode(1, Now.AddMinutes(-29), 1, 2),
            Score(2, Now.AddMinutes(-20), 8),
        ];
        await AddInOrderAsync(db, [.. rows]);
        return rows;
    }

    [Fact]
    public async Task DeleteActivity_AnswersTheHistoryAndLatestUpdatesInCamelCase()
    {
        using var db = CreateDb();
        var rows = await SeedAsync(db);
        var scoreRow = rows[2];

        var result = await CreateController(db).DeleteActivity(
            new DeleteActivityLogsRequest([scoreRow.EventId]), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(200, ok.StatusCode);
        Assert.IsType<ActivityDeletionResultDto>(ok.Value);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value, PipelineJson));
        var root = json.RootElement;
        Assert.Equal(["history", "recentActivity"], root.EnumerateObject().Select(p => p.Name));

        var history = Assert.Single(root.GetProperty("history").EnumerateArray()); // the episodes run is left
        Assert.Equal(
            ["id", "timestamp", "animeId", "animeTitle", "animeEnglishTitle", "pictureUrl", "changeType", "changeDetail", "summary", "logIds"],
            history.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Episodes 1-2", history.GetProperty("summary").GetString());
        Assert.Equal("EpisodeIncremented", history.GetProperty("changeType").GetString());
        Assert.Equal(
            new[] { rows[0].EventId, rows[1].EventId }.Order(),
            history.GetProperty("logIds").EnumerateArray().Select(e => e.GetGuid()).Order());

        var recent = Assert.Single(root.GetProperty("recentActivity").EnumerateArray());
        Assert.Equal(1, recent.GetProperty("animeId").GetInt32());
        Assert.False(recent.TryGetProperty("logIds", out _)); // Latest updates keeps its own shape
    }

    [Fact]
    public async Task DeleteActivity_DeletesTheRecordsBehindTheRows()
    {
        using var db = CreateDb();
        var rows = await SeedAsync(db);

        await CreateController(db).DeleteActivity(
            new DeleteActivityLogsRequest([rows[0].EventId, rows[1].EventId]), CancellationToken.None);

        Assert.Equal([rows[2].EventId], await db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync());
        Assert.Equal(2, await db.DeletedActivityLogs.CountAsync());
    }

    [Fact]
    public async Task DeleteActivity_AnswersAnEmptyHistoryWhenEverythingWasDeleted()
    {
        using var db = CreateDb();
        var rows = await SeedAsync(db);

        var result = await CreateController(db).DeleteActivity(
            new DeleteActivityLogsRequest(rows.Select(r => r.EventId).ToList()), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal("""{"history":[],"recentActivity":[]}""", JsonSerializer.Serialize(ok.Value, PipelineJson));
    }

    [Fact]
    public async Task DeleteActivity_IdsThatMatchNothingStillAnswerTheCurrentState()
    {
        using var db = CreateDb();
        await SeedAsync(db);

        var result = await CreateController(db).DeleteActivity(
            new DeleteActivityLogsRequest([Guid.NewGuid()]), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var answer = Assert.IsType<ActivityDeletionResultDto>(ok.Value);
        Assert.Equal(2, answer.History.Count);
        Assert.Equal(3, await db.ActivityLogs.CountAsync());
    }

    // --- 400 ---

    private sealed class RecordingDeletion : IActivityLogDeletionService
    {
        public List<IReadOnlyCollection<Guid>> Calls { get; } = [];
        public Task DeleteAsync(IReadOnlyCollection<Guid> logIds, CancellationToken ct = default)
        {
            Calls.Add(logIds);
            return Task.CompletedTask;
        }
    }

    public static TheoryData<DeleteActivityLogsRequest?> RefusedRequests() => new()
    {
        null,
        new DeleteActivityLogsRequest(null),
        new DeleteActivityLogsRequest([]),
    };

    [Theory]
    [MemberData(nameof(RefusedRequests))]
    public async Task DeleteActivity_AMissingOrEmptyListIs400AndDeletesNothing(DeleteActivityLogsRequest? request)
    {
        using var db = CreateDb();
        await SeedAsync(db);
        var deletion = new RecordingDeletion();

        var result = await CreateController(db, deletion).DeleteActivity(request, CancellationToken.None);

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(400, bad.StatusCode);
        Assert.Equal("""{"error":"logIds must list at least one history record."}""", JsonSerializer.Serialize(bad.Value, PipelineJson));
        Assert.Empty(deletion.Calls);
        Assert.Equal(3, await db.ActivityLogs.CountAsync());
    }

    [Fact]
    public void ARequestBodyWithAMissingListOrANonGuidValueDoesNotReadAsAList()
    {
        // MVC binds the body with the same options: a missing member reads as null (refused above),
        // and a value that is not a GUID cannot be read at all (the framework answers 400).
        var missing = JsonSerializer.Deserialize<DeleteActivityLogsRequest>("{}", PipelineJson);
        Assert.Null(missing!.LogIds);

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<DeleteActivityLogsRequest>("""{"logIds":["not-a-guid"]}""", PipelineJson));

        var read = JsonSerializer.Deserialize<DeleteActivityLogsRequest>(
            """{"logIds":["0f8fad5b-d9cb-469f-a165-70867728950e"]}""", PipelineJson);
        Assert.Equal([Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e")], read!.LogIds);
    }

    // --- 403 without the header, as for every other write ---

    [Fact]
    public void TheRouteIsAPostUnderApi()
    {
        var action = typeof(ProfileController).GetMethod(nameof(ProfileController.DeleteActivity))!;

        var attribute = Assert.Single(action.GetCustomAttributes<HttpPostAttribute>());
        Assert.Equal("api/profile/activity/delete", attribute.Template);
    }

    [Fact]
    public async Task APostWithoutTheHeaderIsRefusedBeforeTheControllerRuns()
    {
        var nextInvoked = false;
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = Route;

        await CrossSiteRequestGuard.Invoke(context, _ => { nextInvoked = true; return Task.CompletedTask; });

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.False(nextInvoked);
    }

    [Fact]
    public async Task APostWithTheHeaderReachesTheController()
    {
        var nextInvoked = false;
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = Route;
        context.Request.Headers[CrossSiteRequestGuard.HeaderName] = CrossSiteRequestGuard.HeaderValue;

        await CrossSiteRequestGuard.Invoke(context, _ => { nextInvoked = true; return Task.CompletedTask; });

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.True(nextInvoked);
    }

    private sealed class NoWatchingDays : IProfileWatchingDaysService
    {
        public Task<ProfileWatchingDaysDto> GetWatchingDaysAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }
}
