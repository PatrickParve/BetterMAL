using System.Text.Json;
using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Tests.Services.Scheduling;
using Microsoft.AspNetCore.Mvc;

namespace AnimeTracker.Api.Tests.Controllers;

// TimeZoneController (add-time-zone-setting-and-fix-dates design D6, D7): both saves answer with
// the time zone as it then stands, and refuse a name that is no time zone. What a save does is
// AppTimeZoneTests'.
public class TimeZoneControllerTests
{
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web);

    private static string Json(IActionResult result) =>
        JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(result).Value, WireJson);

    [Fact]
    public async Task TheFirstSaveAnswersWithWhatIsStored()
    {
        var kit = new AppTimeZoneKit(AppTimeZoneKit.Noon);
        var controller = new TimeZoneController(kit.Zone);
        const string stockholm = """{"saved":true,"zones":[{"zone":"Europe/Stockholm","from":null}],"today":"2026-12-27"}""";

        Assert.Equal(stockholm, Json(await controller.SaveFirst(new FirstTimeZoneRequest("Europe/Stockholm"))));
        Assert.Equal(stockholm, Json(await controller.SaveFirst(new FirstTimeZoneRequest("Asia/Tokyo"))));
    }

    [Fact]
    public async Task AChangeAnswersWithBothZones()
    {
        var kit = new AppTimeZoneKit(AppTimeZoneKit.Noon);
        var controller = new TimeZoneController(kit.Zone);
        await controller.SaveFirst(new FirstTimeZoneRequest("Europe/Helsinki"));

        Assert.Equal(
            """{"saved":true,"zones":[{"zone":"Europe/Helsinki","from":null},{"zone":"Pacific/Kiritimati","from":"2026-12-27T10:00:00+00:00"}],"today":"2026-12-28"}""",
            Json(await controller.Set(new TimeZoneRequest("Pacific/Kiritimati"))));
        Assert.Equal(
            """{"saved":true,"zones":[{"zone":"Pacific/Kiritimati","from":null}],"today":"2026-12-28"}""",
            Json(await controller.Set(new TimeZoneRequest("Pacific/Kiritimati", AllDays: true))));
    }

    [Fact]
    public async Task AnUnknownNameIsA400WithAReason()
    {
        var controller = new TimeZoneController(new AppTimeZoneKit(AppTimeZoneKit.Noon).Zone);

        foreach (var result in new[]
                 {
                     await controller.SaveFirst(new FirstTimeZoneRequest("Mars/Olympus_Mons")),
                     await controller.Set(new TimeZoneRequest("Mars/Olympus_Mons")),
                 })
        {
            var body = JsonSerializer.SerializeToElement(Assert.IsType<BadRequestObjectResult>(result).Value, WireJson);
            Assert.Equal("Unknown time zone 'Mars/Olympus_Mons'.", body.GetProperty("error").GetString());
        }

        Assert.IsType<BadRequestObjectResult>(await controller.SaveFirst(null));
        Assert.IsType<BadRequestObjectResult>(await controller.Set(null));
    }
}
