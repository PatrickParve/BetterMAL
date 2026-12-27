using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Artwork;
using AnimeTracker.Api.Services.Airing.AniList;
using AnimeTracker.Api.Services.AnimeThemes;
using AnimeTracker.Api.Services.AppVersion;
using AnimeTracker.Api.Services.Compare;
using AnimeTracker.Api.Services.Dashboard;
using AnimeTracker.Api.Services.Detail;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Games;
using AnimeTracker.Api.Services.IdMapping;
using AnimeTracker.Api.Services.Import;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Jobs;
using AnimeTracker.Api.Services.Library;
using AnimeTracker.Api.Services.ListBackup;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Auth;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Ranking.ThisOrThat;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.ScoreHistory;
using AnimeTracker.Api.Services.Search;
using AnimeTracker.Api.Services.Season;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Setup;
using AnimeTracker.Api.Services.Studios;
using AnimeTracker.Api.Services.Sync;
using AnimeTracker.Api.Services.Tmdb;
using AnimeTracker.Api.Services.Transfer;
using AnimeTracker.Api.Services.Updates;
using AnimeTracker.Api.Services.Wrapped;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);

// Run natively (Development), the backend reads the repo-root .env that
// Docker Compose reads. Must come before anything reads configuration.
DevDotEnvOverlay.Apply(builder.Configuration, builder.Environment);

// Add services to the container.

builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddDbContext<AnimeTrackerDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

builder.Services.AddScoped<IAnimeMetadataRepository, AnimeMetadataRepository>();
builder.Services.AddScoped<IUserAnimeEntryRepository, UserAnimeEntryRepository>();
builder.Services.AddScoped<IActivityLogRepository, ActivityLogRepository>();
builder.Services.AddScoped<ITopAnimeSelectionRepository, TopAnimeSelectionRepository>();
builder.Services.AddScoped<ISeasonRepository, SeasonRepository>();
builder.Services.AddScoped<ITopAnimeRepository, TopAnimeRepository>();
builder.Services.AddScoped<IEpisodeAiringRepository, EpisodeAiringRepository>();

// --- MAL API integration ---
builder.Services.Configure<MalOptions>(builder.Configuration.GetSection(MalOptions.SectionName));

// Optional: with no key, TMDB access stays off and the rest of the app is
// unaffected (spec `tmdb-artwork`).
builder.Services.Configure<TmdbOptions>(builder.Configuration.GetSection(TmdbOptions.SectionName));

builder.Services.AddSingleton<MalRequestPacer>();
builder.Services.AddSingleton<MalServiceHealth>();
builder.Services.AddSingleton<MalSearchCache>();
builder.Services.AddSingleton<IAnimeSearchIndex, AnimeSearchIndexCache>();
builder.Services.AddSingleton<MalOAuthStateStore>();
builder.Services.AddSingleton<IMalTokenProvider, MalTokenProvider>();

builder.Services.AddScoped<IMalTokenStore, MalTokenStore>();
builder.Services.AddScoped<IMalOAuthService, MalOAuthService>();

builder.Services.AddTransient<MalAuthPacingHandler>();
builder.Services.AddHttpClient<IMalClient, MalClient>(client =>
{
    client.BaseAddress = new Uri("https://api.myanimelist.net/v2/");
}).AddHttpMessageHandler<MalAuthPacingHandler>();

// The same client for first-run setup's two list reads (IMalSetupClient). A typed
// client per interface, on the same handler: the pacing and 403 backoff are shared
// through the singleton MalRequestPacer, so setup's requests and everyone else's
// still go out at one pace.
builder.Services.AddHttpClient<IMalSetupClient, MalClient>(client =>
{
    client.BaseAddress = new Uri("https://api.myanimelist.net/v2/");
}).AddHttpMessageHandler<MalAuthPacingHandler>();

// And for the compare page's single-anime read (IMalCompareClient), on the same
// handler and so at the same shared pace.
builder.Services.AddHttpClient<IMalCompareClient, MalClient>(client =>
{
    client.BaseAddress = new Uri("https://api.myanimelist.net/v2/");
}).AddHttpMessageHandler<MalAuthPacingHandler>();

// And for a studio MyAnimeList link's one read of an anime's studios (IMalStudioClient),
// the same way.
builder.Services.AddHttpClient<IMalStudioClient, MalClient>(client =>
{
    client.BaseAddress = new Uri("https://api.myanimelist.net/v2/");
}).AddHttpMessageHandler<MalAuthPacingHandler>();

// And for another user's public list, which the compare page reads by user name
// (IMalPublicListClient). The one of the five without request logging, since the name is in
// the address, so its registration has a method of its own.
builder.Services.AddMalPublicListClient();

// Plain client-factory client for OAuth token endpoint calls (different base
// address/host than the v2 API client above).
builder.Services.AddHttpClient();

builder.Services.AddHostedService<MalTokenRefreshBackgroundService>();

// --- Background jobs (shared lifecycle, design.md D1) ---
// One typed singleton per job, so DI and constructors stay typed rather than
// keyed. sync-now, reconciliation and the held-decision pair also run through
// the shared BackgroundJobRunner (design.md D4); the other three keep their
// existing trigger/background-service shape (Non-Goals: not moved onto the
// runner in this change).
builder.Services.AddSingleton<AiringFullRefreshProgress>();
builder.Services.AddSingleton<SeriesBulkBuildProgress>();
builder.Services.AddSingleton<SyncNowProgress>();
builder.Services.AddSingleton<ReconcileProgress>();
builder.Services.AddSingleton<HeldDecisionProgress>();
builder.Services.AddSingleton<BackgroundJobRunner>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BackgroundJobRunner>());

// --- First-run setup ---
// Whether setup has finished, which every job it holds back awaits and which
// the API's request gate reads. Loaded from the database after the migration
// below.
builder.Services.AddSingleton<SetupGate>();
builder.Services.AddSingleton<ISetupTrigger, SetupTrigger>();
builder.Services.AddSingleton<SetupRunState>();
builder.Services.AddSingleton<SetupCoordinator>();
builder.Services.AddSingleton<ISetupCoordinator>(sp => sp.GetRequiredService<SetupCoordinator>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<SetupCoordinator>());
builder.Services.AddScoped<SetupStatusService>();

// --- Initial import ---
builder.Services.AddSingleton<ListImportProgress>();
builder.Services.AddSingleton<IImportTrigger, ImportTrigger>();
builder.Services.AddScoped<IInitialImportService, InitialImportService>();
builder.Services.AddHostedService<InitialImportBackgroundService>();

// --- List editing & write-sync ---
builder.Services.AddSingleton<IEntrySyncScheduler, DebouncedEntrySyncScheduler>();
builder.Services.AddScoped<IUserAnimeEntryEditService, UserAnimeEntryEditService>();
builder.Services.AddScoped<IAiringWatchStatusService, AiringWatchStatusService>();

// --- Write-sync retry & reconciliation ---
builder.Services.AddScoped<IEntryPushService, EntryPushService>();
builder.Services.AddSingleton<ReconciliationRunGate>();
builder.Services.AddScoped<IReconciliationService, ReconciliationService>();
builder.Services.AddScoped<IHeldChangeService, HeldChangeService>();
builder.Services.AddScoped<IStartupPendingSyncHold, StartupPendingSyncHold>();
builder.Services.AddHostedService<PendingSyncRetryBackgroundService>();
builder.Services.AddHostedService<ReconciliationBackgroundService>();

// --- Metadata & score refresh ---
builder.Services.AddScoped<IAnimeUpdateRelevance, AnimeUpdateRelevance>();
builder.Services.AddScoped<IAnimeUpdateRecorder, AnimeUpdateRecorder>();
builder.Services.AddScoped<IAnimeScoreRecorder, AnimeScoreRecorder>();
builder.Services.AddScoped<IScoreHistoryService, ScoreHistoryService>();
builder.Services.AddScoped<IScoreHistoryRefreshService, ScoreHistoryRefreshService>();
builder.Services.AddScoped<IAnimeMetadataChangeDetector, AnimeMetadataChangeDetector>();
builder.Services.AddScoped<IAnnouncementResolutionService, AnnouncementResolutionService>();
builder.Services.AddScoped<IAnimeUpdateService, AnimeUpdateService>();
builder.Services.AddScoped<IMetadataRefreshService, MetadataRefreshService>();
builder.Services.AddHostedService<MetadataRefreshBackgroundService>();
builder.Services.AddScoped<IPictureRefreshService, PictureRefreshService>();
builder.Services.AddScoped<IArtworkSelectionService, ArtworkSelectionService>();

// Single-flight lock shared by every visit-triggered live fetch (season,
// top-anime ranking, anime detail) so concurrent requests for the same
// subject collapse into one MAL fetch instead of racing.
builder.Services.AddSingleton<RefreshGate>();

// --- The app's time zone (spec `app-time-zone`) ---
// The interface resolves to the converter AppTimeZone hands a change to. Registered apart they
// would be two, and a change would never reach the readers.
builder.Services.AddSingleton<BroadcastLocalTimeConverter>();
builder.Services.AddSingleton<IBroadcastLocalTimeConverter>(sp => sp.GetRequiredService<BroadcastLocalTimeConverter>());
builder.Services.AddSingleton<AppTimeZone>();

// --- Search ---
builder.Services.AddScoped<SeriesSearchLookup>();
builder.Services.AddScoped<IAnimeSearchService, AnimeSearchService>();
builder.Services.AddScoped<StudioSearchService>();

// --- Series ranking (Top series) ---
builder.Services.AddScoped<SeriesRankingLookup>();

// --- Series list (Series page) ---
builder.Services.AddScoped<SeriesListService>();
builder.Services.AddScoped<SeriesRankService>();

// --- Main dashboard ---
builder.Services.AddScoped<IMainDashboardService, MainDashboardService>();

// --- External id mapping (MAL -> TMDB/IMDb) ---
// Synced weekly as a step of the airing tick (EpisodeScheduleRefreshBackgroundService),
// in a scope of its own; a plain named client, since it talks to GitHub, not an API.
builder.Services.AddHttpClient(AnimeIdMappingSyncService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromMinutes(2);
});
builder.Services.AddScoped<IAnimeIdMappingSyncService, AnimeIdMappingSyncService>();

// The hand-edited custom mapping (design.md D19): read on top of the synced
// mapping by everything that reads the mapping, never written into it. The file
// is custom/id-mapping.json, looked for in the working directory and the two
// folders above it (backend/custom from the project folder, /app/custom in the
// image) unless IdMapping:CustomFile (IdMapping__CustomFile) says otherwise, and
// is re-read whenever it changes.
builder.Services.AddSingleton<ICustomIdMappings>(services => new CustomIdMappings(
    CustomIdMappings.CandidatePaths(builder.Configuration["IdMapping:CustomFile"], Directory.GetCurrentDirectory()),
    services.GetRequiredService<ILogger<CustomIdMappings>>()));
builder.Services.AddScoped<IAnimeIdMappingResolver, AnimeIdMappingResolver>();

// --- TMDB images (spec `tmdb-artwork`) ---
// The v3 key travels in the query string, so nothing may log a request URI
// (design.md D4). IHttpClientFactory's own request logging prints URIs but,
// since .NET 9, redacts query strings; System.Net.Http.DisableUriRedaction
// must stay off.
builder.Services.AddHttpClient<ITmdbClient, TmdbClient>(client =>
{
    client.BaseAddress = new Uri("https://api.themoviedb.org/3/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
// A singleton, so that all requests to TMDB keep to one pace.
builder.Services.AddSingleton<TmdbRequestPacer>();
builder.Services.AddScoped<ITmdbArtworkService, TmdbArtworkService>();

// TMDB's terms cap how long its data may be cached (design.md D20): sets not
// refetched for 150 days are deleted, as a step of the airing tick like the
// mapping sync above, in a scope of its own.
builder.Services.AddScoped<ITmdbCachePurgeService, TmdbCachePurgeService>();

// --- AnimeThemes catalogue (spec `anime-themes`) ---
// Openings and endings, stored as text and links and refreshed weekly, one slow
// request at a time. A hosted service of its own, on its own hourly tick: the
// read can take many minutes, so it must not hold up the airing work, and it
// calls neither MAL nor AniList, so it doesn't wait for first-run setup. Nothing
// else reads AnimeThemes' API: every page uses the stored rows.
builder.Services.AddHttpClient<IAnimeThemesClient, AnimeThemesClient>(AnimeThemesClient.Configure);
builder.Services.AddScoped<IAnimeThemesCatalogueSyncService, AnimeThemesCatalogueSyncService>();
builder.Services.AddHostedService<AnimeThemesCatalogueBackgroundService>();
builder.Services.AddScoped<IAnimeThemesReads, AnimeThemesReads>();

// The search page's OP/ED mode (spec `theme-search`): the catalogue held in memory, which the weekly
// refresh invalidates after its save, and the read-only service over it. It reads stored data only and
// is given no client, so nothing here can call AnimeThemes or MyAnimeList.
builder.Services.AddSingleton<IThemeSearchIndex, ThemeSearchIndex>();
builder.Services.AddScoped<IThemeSearchService, ThemeSearchService>();

// --- Update check (spec `app-version`) ---
// The version this build carries, read once from its own assembly (not the entry
// assembly, which under test is the test host). An hourly tick of its own asks GitHub
// for the latest release when no check has succeeded in a day, unauthenticated and
// on GitHub's public API. Like the AnimeThemes tick it calls neither MAL nor AniList,
// so it doesn't wait for first-run setup. The app-status read and its seen report use
// the same service and read only the stored record: nothing a page reads reaches
// GitHub.
builder.Services.AddSingleton(RunningVersion.Of(typeof(Program).Assembly));
builder.Services.AddHttpClient<IGitHubReleaseClient, GitHubReleaseClient>(GitHubReleaseClient.Configure);
builder.Services.AddScoped<UpdateCheckService>();
builder.Services.AddHostedService<UpdateCheckBackgroundService>();

// --- Airing schedule ---
builder.Services.AddScoped<IAiringScheduleService, AiringScheduleService>();

// Per-episode air dates from AniList (break-aware), persisted in
// EpisodeAiring rows and refreshed in the background — no in-memory cache and
// no cadence-estimate fallback; a value not backed by a stored row is unknown.
builder.Services.AddSingleton<AniListRequestPacer>();
builder.Services.AddSingleton<AniListServiceHealth>();
builder.Services.AddHttpClient<IAniListClient, AniListClient>(client =>
{
    client.BaseAddress = new Uri("https://graphql.anilist.co/");
});
builder.Services.AddScoped<IEpisodeScheduleService, EpisodeScheduleService>();
builder.Services.AddScoped<AniListRelationStore>();

// Studio links (spec `studio-links`): the studios' AniList ids, learned in the AniList
// lookups above that already run and, for a studio nothing has taught the app yet, when
// its link is first followed. No timer and no background pass.
builder.Services.AddScoped<StudioLinkStore>();
builder.Services.AddScoped<StudioLinkResolver>();
builder.Services.AddScoped<StudioPageService>();
builder.Services.AddScoped<MalStudioLinkResolver>();
builder.Services.AddScoped<IEpisodeScheduleRefreshService, EpisodeScheduleRefreshService>();
builder.Services.AddHostedService<EpisodeScheduleRefreshBackgroundService>();
builder.Services.AddSingleton<INewEntryRefreshTrigger, NewEntryRefreshTrigger>();
builder.Services.AddHostedService<NewEntryRefreshBackgroundService>();

// Relation confidence: resolves prequel/sequel/parent-story references and
// classifies edge confidence; adjudication fetches AniList relations for
// anime that would otherwise never get an AniList lookup at all.
builder.Services.AddScoped<IRelationResolver, RelationResolver>();
builder.Services.AddScoped<IRelationAdjudicationService, RelationAdjudicationService>();
builder.Services.AddHostedService<RelationAdjudicationBackgroundService>();

// Background series build, scheduled from search when a top match has no
// stored series yet (design.md decision 6) — same trigger shape as above.
builder.Services.AddSingleton<ISeriesBuildTrigger, SeriesBuildTrigger>();
builder.Services.AddHostedService<SeriesBuildTriggerBackgroundService>();

// Manual "refresh all airing data" (settings page) — mirrors the
// build-all-series trigger/progress-tracker/background-service shape.
builder.Services.AddSingleton<IAiringFullRefreshTrigger, AiringFullRefreshTrigger>();
builder.Services.AddHostedService<AiringFullRefreshBackgroundService>();

// Manual "build all series from my list" (settings page) — mirrors the same
// trigger/progress-tracker/background-service shape (design.md decision 6).
builder.Services.AddSingleton<ISeriesBulkBuildTrigger, SeriesBulkBuildTrigger>();
builder.Services.AddHostedService<SeriesBulkBuildBackgroundService>();

// --- Season browsing ---
builder.Services.AddScoped<ISeasonBrowseService, SeasonBrowseService>();

// --- Library views (my list / top anime) ---
builder.Services.AddScoped<IMyListService, MyListService>();
builder.Services.AddScoped<ITopAnimeService, TopAnimeService>();
builder.Services.AddScoped<IMyTopAnimeService, MyTopAnimeService>();

// --- Anime ranking ---
builder.Services.AddScoped<IAnimeRankingService, AnimeRankingService>();
builder.Services.AddScoped<IThisOrThatService, ThisOrThatService>();

// --- Profile stats ---
builder.Services.AddScoped<IProfileService, ProfileService>();
builder.Services.AddScoped<IActivityLogDeletionService, ActivityLogDeletionService>();
builder.Services.AddScoped<IProfileWatchingDaysService, ProfileWatchingDaysService>();

// --- Recap ---
builder.Services.AddScoped<IRecapService, RecapService>();
builder.Services.AddScoped<IRecapAvailabilityService, RecapAvailabilityService>();

// --- Year's Wrapped (spec `year-wrapped`) ---
// The period is read by the recap's own reader, so the two agree on what a period holds.
// Stored data alone: the songs come from the stored AnimeThemes catalogue, and the browser
// plays them straight from AnimeThemes.
builder.Services.AddScoped<RecapPeriodReader>();
builder.Services.AddScoped<IWrappedYearsService, WrappedYearsService>();
// What a Wrapped tells (spec `wrapped-story`). Only its own follow-up asks TMDB for the pictures
// it has none of.
builder.Services.AddScoped<IWrappedStoryService, WrappedStoryService>();

// --- Games ---
// Random.Shared is safe to use from every request at once; the services take a
// Random so their tests can hand them a seeded one.
builder.Services.AddSingleton(Random.Shared);
builder.Services.AddScoped<GameLobbyReads>();
builder.Services.AddScoped<IHigherOrLowerService, HigherOrLowerService>();
builder.Services.AddScoped<IGameAnimeDetails, GameAnimeDetails>();
builder.Services.AddScoped<IGuessTheAnimeService, GuessTheAnimeService>();

// Timeline (spec `timeline-game`). Deals, judges and reveals from stored data only, so it makes
// no MyAnimeList or AniList request. The deal shares the app's Random, as the other draws do.
builder.Services.AddScoped<TimelineDeal>();
builder.Services.AddScoped<ITimelineService, TimelineService>();

// Guess the Opening/Ending (spec `guess-the-theme`). It draws, judges and reveals from the stored
// catalogue, so it makes no MyAnimeList or AniList request. The relay is the one thing that reads
// AnimeThemes' media hosts: a song's audio and video, read ahead and held in memory for the game
// that wants them (singletons, since that outlives a request), and a one-byte check of a file that
// failed to load. A named client that follows no redirect and keeps no cookie, since the host sets
// cookies and a redirect could leave the allow-listed host.
builder.Services.AddScoped<GuessTheThemeDraw>();
builder.Services.AddScoped<IGuessTheThemeService, GuessTheThemeService>();
builder.Services.AddHttpClient(AnimeThemesMediaRelay.HttpClientName, AnimeThemesMediaRelay.Configure)
    .ConfigurePrimaryHttpMessageHandler(AnimeThemesMediaRelay.CreateHandler);
builder.Services.AddSingleton<IAnimeThemesMediaRelay, AnimeThemesMediaRelay>();
builder.Services.AddSingleton<IAnimeThemesMediaHold, AnimeThemesMediaHold>();
builder.Services.AddSingleton<GuessTheThemeOnDeck>();

// --- Single anime detail page ---
builder.Services.AddScoped<IAnimeDetailService, AnimeDetailService>();

// --- Series page ---
builder.Services.AddScoped<SeriesGraphBuilder>();
builder.Services.AddScoped<ISeriesService, SeriesService>();

// --- Device-to-device transfer ---
builder.Services.AddScoped<IDeviceIdentityInitializer, DeviceIdentityInitializer>();
builder.Services.AddScoped<IExportService, ExportService>();
builder.Services.AddScoped<IListBackupService, ListBackupService>();

// --- List comparison (spec `list-comparison`) ---
// One store for the anime both of the page's reads bring: its fetch of one, and a user's list.
builder.Services.AddScoped<CompareAnimeStore>();
builder.Services.AddScoped<ICompareAnimeService, CompareAnimeService>();
builder.Services.AddScoped<ICompareMalListService, CompareMalListService>();

builder.Services.AddSingleton<ITransferImportProgressTracker, TransferImportProgressTracker>();
builder.Services.AddSingleton<ITransferImportTrigger, TransferImportTrigger>();
builder.Services.AddScoped<ITransferImportService, TransferImportService>();
builder.Services.AddScoped<TransferImportRunner>();
builder.Services.AddHostedService<TransferImportBackgroundService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// The automatic UseRouting selects an endpoint ahead of user middleware, but
// endpoints only execute in the automatic UseEndpoints at the very end of the
// pipeline, so this still refuses a request before any controller/service
// runs (design.md D4).
app.Use(CrossSiteRequestGuard.Invoke);

// After the guard, so a cross-site request is still a 403. Until first-run
// setup has finished this refuses every /api request but setup's own. It is an
// allow-list on purpose: many reads start MAL or AniList work indirectly (a
// visit refresh, a series build, a season refresh, a live search), and a
// deny-list of the ones that do would have to grow with every endpoint added
// (add-first-run-setup design D4).
app.Use(SetupRequestGate.Invoke);

app.UseAuthorization();

app.MapControllers();

using (var startupScope = app.Services.CreateScope())
{
    var db = startupScope.ServiceProvider.GetRequiredService<AnimeTrackerDbContext>();
    db.Database.Migrate();

    // Right after the migration, before anything reads a day (add-time-zone-setting-and-fix-dates
    // design D1).
    await startupScope.ServiceProvider.GetRequiredService<AppTimeZone>().LoadAsync();

    // Right after the migration and before app.Run(), so no hosted service or
    // request can observe the gate unloaded (add-first-run-setup design D2).
    await startupScope.ServiceProvider.GetRequiredService<SetupGate>().LoadAsync();

    // Right after the migration, so a device identity exists before
    // anything — a hosted service, a controller, an export request — could
    // read it (export-data-mal-cannot-carry design.md D6).
    var deviceIdentityInitializer = startupScope.ServiceProvider.GetRequiredService<IDeviceIdentityInitializer>();
    await deviceIdentityInitializer.EnsureAsync();

    // Stamped here, immediately after the migration and before app.Run(), so
    // it is committed before any hosted service, controller, or debounce
    // timer can push a pending row (design.md D2).
    var startupHold = startupScope.ServiceProvider.GetRequiredService<IStartupPendingSyncHold>();
    await startupHold.ApplyAsync();

    // Read the custom mapping once now, so that its "loaded" line and any
    // warning about an entry appear at start-up rather than at the first page
    // that happens to read the mapping.
    _ = startupScope.ServiceProvider.GetRequiredService<ICustomIdMappings>().Current;
}

app.Run();
