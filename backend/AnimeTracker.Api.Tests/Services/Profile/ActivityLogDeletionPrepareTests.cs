using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Profile;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Profile.ActivityDeletionKit;

namespace AnimeTracker.Api.Tests.Services.Profile;

// ActivityLogDeletionService.PrepareAsync (fix-log-records-rewatches-and-undo design D12): a deletion
// inside an edit, which leaves the saving to that edit and the rest of its changes as they are.
public class ActivityLogDeletionPrepareTests
{
    private static readonly DateTimeOffset T0 = new(2026, 8, 14, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ItSavesNothingAndTheEditsOwnSaveDoesAllOfIt()
    {
        var name = Guid.NewGuid().ToString();
        ActivityLog[] rows = [Episode(1, T0, 3, 4), Episode(1, T0.AddMinutes(1), 4, 5), Episode(1, T0.AddMinutes(2), 5, 6)];
        using (var seed = CreateDb(name))
        {
            await SeedAnimeAsync(seed, 1);
            seed.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, Status = WatchStatus.Watching, EpisodesWatched = 6 });
            await AddInOrderAsync(seed, rows);
        }

        using var db = CreateDb(name);
        (await db.UserAnimeEntries.SingleAsync()).EpisodesWatched = 4;
        var written = Episode(1, T0, 3, 5);
        db.ActivityLogs.Add(written);

        Assert.True(await ActivityLogDeletionService.PrepareAsync(db, [rows[1].EventId, rows[2].EventId]));

        Assert.Equal((6, 3, 0), await StoredAsync(name));
        await db.SaveChangesAsync();
        Assert.Equal((4, 2, 2), await StoredAsync(name));
        using var after = CreateDb(name);
        Assert.Equal(
            new[] { rows[0].EventId, written.EventId }.Order(), (await after.ActivityLogs.Select(l => l.EventId).ToListAsync()).Order());
        Assert.Equal(
            new[] { rows[1].EventId, rows[2].EventId }.Order(), (await after.DeletedActivityLogs.Select(d => d.EventId).ToListAsync()).Order());
    }

    [Fact]
    public async Task AnIdThatIsRememberedAlreadyIsRememberedOnce()
    {
        var name = Guid.NewGuid().ToString();
        var row = Episode(1, T0, 0, 1);
        using (var seed = CreateDb(name))
        {
            await SeedAnimeAsync(seed, 1);
            seed.DeletedActivityLogs.Add(new DeletedActivityLog { EventId = row.EventId });
            await AddInOrderAsync(seed, row);
        }

        using var db = CreateDb(name);
        Assert.True(await ActivityLogDeletionService.PrepareAsync(db, [row.EventId]));
        await db.SaveChangesAsync();

        Assert.Empty(await db.ActivityLogs.ToListAsync());
        Assert.Equal(row.EventId, Assert.Single(await db.DeletedActivityLogs.ToListAsync()).EventId);
    }

    [Fact]
    public async Task WhereNoneIsStoredItSaysSoAndPreparesNothing()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        await AddInOrderAsync(db, Episode(1, T0, 0, 1));

        Assert.False(await ActivityLogDeletionService.PrepareAsync(db, [Guid.NewGuid()]));
        Assert.False(await ActivityLogDeletionService.PrepareAsync(db, []));

        Assert.False(db.ChangeTracker.HasChanges());
    }

    private static async Task<(int Episodes, int Records, int Remembered)> StoredAsync(string name)
    {
        using var db = CreateDb(name);
        return ((await db.UserAnimeEntries.SingleAsync()).EpisodesWatched, await db.ActivityLogs.CountAsync(), await db.DeletedActivityLogs.CountAsync());
    }
}
