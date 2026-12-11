using System.Text;
using System.Text.Json;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.ListBackup;
using AnimeTracker.Api.Services.Transfer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AnimeTracker.Api.Tests.Services.AppVersion;

// data-persistence spec, "Update check record" (add-update-notice design D6): the
// device-transfer export and the list backup read named tables, and the update check's
// record is not one of them. Both files are produced from a database that holds the
// record and some list data, and searched as text.
public class UpdateCheckRecordStaysOnThisDeviceTests
{
    /// <summary>The record's values and every name it goes by, as C# or as JSON.</summary>
    private static readonly string[] RecordTraces =
    [
        "1.3.0", "v1.3.0",
        "UpdateCheck", "LatestVersion", "LatestTag", "CheckedAt", "SeenVersion",
    ];

    // ExportService opens an explicit transaction, which InMemory otherwise rejects
    // (as ExportServiceTests does).
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    /// <summary>A device with a list, a ranking and a picture choice, so both files
    /// carry something.</summary>
    private static async Task SeedListAsync(
        AnimeTrackerDbContext db, string title = "Anime 1", string pictureUrl = "https://example.com/1.jpg")
    {
        db.DeviceIdentities.Add(new DeviceIdentity { DeviceId = Guid.NewGuid() });
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = 1,
            Title = title,
            SelectedPictureUrl = pictureUrl,
            SelectedPictureModifiedAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 1, EpisodesWatched = 12 });
        await db.SaveChangesAsync();
        await new TopAnimeSelectionRepository(db).ReplaceAllAsync([1], DateTimeOffset.UtcNow.AddDays(-2));
    }

    private static async Task SeedRecordAsync(AnimeTrackerDbContext db)
    {
        await UpdateCheckTestKit.SeedAsync(db, "1.3.0", "v1.3.0", DateTimeOffset.UtcNow.AddHours(-3), seenVersion: "1.3.0");
        Assert.Single(db.UpdateCheckStates);
    }

    private static async Task<string> TransferFileAsync(AnimeTrackerDbContext db)
    {
        var (bytes, _) = await new ExportService(db, new TopAnimeSelectionRepository(db), new ActivityLogRepository(db)).ExportAsync(null);
        return Encoding.UTF8.GetString(bytes);
    }

    private static async Task<string> BackupFileAsync(AnimeTrackerDbContext db)
    {
        var (bytes, _) = await new ListBackupService(db).ExportAsync(null);
        return Encoding.UTF8.GetString(bytes);
    }

    private static void AssertCarriesNothingOfTheRecord(string file)
    {
        foreach (var trace in RecordTraces)
            Assert.DoesNotContain(trace, file, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheDeviceTransferExportCarriesNothingFromTheRecord()
    {
        using var db = CreateDb();
        await SeedListAsync(db);
        await SeedRecordAsync(db);

        var file = await TransferFileAsync(db);

        // The file isn't empty: it carries the ranking.
        Assert.Equal(1, JsonDocument.Parse(file).RootElement.GetProperty("ranking").GetProperty("animeIds")[0].GetInt32());
        AssertCarriesNothingOfTheRecord(file);
    }

    [Fact]
    public async Task TheListBackupCarriesNothingFromTheRecord()
    {
        using var db = CreateDb();
        await SeedListAsync(db);
        await SeedRecordAsync(db);

        var file = await BackupFileAsync(db);

        // The file isn't empty: it carries the list.
        Assert.Equal(1, JsonDocument.Parse(file).RootElement.GetProperty("entries")[0].GetProperty("animeId").GetInt32());
        AssertCarriesNothingOfTheRecord(file);
    }

    [Fact]
    public async Task TheSearchWouldFindTheRecordsValuesInEitherFile()
    {
        // The search's own control: the same text where each file does carry it (the
        // transfer file a picture choice, the backup a title) is found, so the two
        // tests above would see the record's values if either file carried them.
        using var db = CreateDb();
        await SeedListAsync(db, title: "Notes for v1.3.0", pictureUrl: "https://example.com/v1.3.0.jpg");

        Assert.Contains("v1.3.0", await TransferFileAsync(db), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("v1.3.0", await BackupFileAsync(db), StringComparison.OrdinalIgnoreCase);
    }
}
