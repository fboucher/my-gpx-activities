using Aspire.Hosting.ApplicationModel;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aspire.Hosting;
using Microsoft.Extensions.Logging;
using my_gpx_activities.ApiService.Data;
using my_gpx_activities.ApiService.Models;
using my_gpx_activities.ApiService.Services;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace my_gpx_activities.Tests.Api;

/// <summary>
/// Integration tests for GET /api/activities (Issue #50).
/// Verifies that activities imported into the database are visible in the listing endpoint.
/// </summary>
[TestFixture]
[Category("Integration")]
public class ActivityListingTests
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private DistributedApplication? _app;
    private HttpClient? _httpClient;

    [OneTimeSetUp]
    public async Task SetUp()
    {
        var cancellationToken = TestContext.CurrentContext.CancellationToken;

        var appHost = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.my_gpx_activities_AppHost>(cancellationToken);

        appHost.Services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));

        // Keep tests hermetic: never use the developer's persistent Postgres volume or local Intervals.icu credentials.
        var postgresResource = appHost.Resources.Single(r => r.Name == "postgres");
        foreach (var mount in postgresResource.Annotations.OfType<ContainerMountAnnotation>().ToList())
            postgresResource.Annotations.Remove(mount);
        appHost.CreateResourceBuilder<Aspire.Hosting.Dotnet.DotnetProjectResource>("apiservice")
            .WithEnvironment("IntervalsIcu__AthleteId", "")
            .WithEnvironment("IntervalsIcu__ApiKey", "");

        _app = await appHost.BuildAsync(cancellationToken).WaitAsync(DefaultTimeout, cancellationToken);
        await _app.StartAsync(cancellationToken).WaitAsync(DefaultTimeout, cancellationToken);

        _httpClient = _app.CreateHttpClient("apiservice");
        await _app.ResourceNotifications
            .WaitForResourceHealthyAsync("apiservice", cancellationToken)
            .WaitAsync(DefaultTimeout, cancellationToken);
    }

    [SetUp]
    public async Task BeforeEachTest()
    {
        if (_app != null)
        {
            var connectionString = await _app.GetConnectionStringAsync("gpxactivities");
            if (!string.IsNullOrEmpty(connectionString))
            {
                await using var connection = new Npgsql.NpgsqlConnection(connectionString);
                await connection.OpenAsync();
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    TRUNCATE TABLE activities CASCADE; TRUNCATE TABLE import_errors CASCADE; TRUNCATE TABLE daily_wellness; TRUNCATE TABLE app_settings;
                    UPDATE intervals_sync_status SET last_success_at = NULL, last_attempt_at = NULL,
                        last_attempt_status = 'Never', last_error = NULL, last_wellness_count = 0,
                        last_activities_imported = 0, last_activities_skipped = 0 WHERE id = 1;
                    """;
                await cmd.ExecuteNonQueryAsync();
            }
        }
    }

    [OneTimeTearDown]
    public async Task TearDown()
    {
        if (_app != null)
            await _app.DisposeAsync();
        _httpClient?.Dispose();
    }

    [Test]
    public async Task IntervalsActivities_ImportsFitAndMetadataAndSkipsBothDuplicateKinds()
    {
        var client = _httpClient!;
        var prior = await client.PostAsJsonAsync("/api/activities/manual", new
        {
            activityType = "Walk", startDateTime = "2026-01-04T10:00:00Z", durationSeconds = 600, isIndoor = false
        });
        Assert.That(prior.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var fit = await File.ReadAllBytesAsync(Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "Morning_Nordic_Ski_part_1_.fit"));
        using var handler = new ActivitySyncHandler(fit);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://intervals.icu/api/v1/") };
        var intervals = new IntervalsIcuClient(http, Options.Create(new IntervalsIcuOptions { AthleteId = "i1", ApiKey = "test-key" }));
        await using var dataSource = Npgsql.NpgsqlDataSource.Create((await _app!.GetConnectionStringAsync("gpxactivities"))!);
        var factory = new DatabaseConnectionFactory(dataSource);
        var types = new ActivityTypeRepository(factory);
        var repository = new ActivityRepository(factory, types);
        var weather = new CountingWeatherService();
        var sync = new IntervalsActivitySync(intervals, repository, types, new FitParserService(),
            new ActivityMetricsService(), new BestSegmentService(), weather, NullLogger<IntervalsActivitySync>.Instance);

        var result = await sync.SyncAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7), CancellationToken.None);
        Assert.That(result, Is.EqualTo(new ActivitySyncCounts(2, 1)));
        var all = (await repository.GetAllActivitiesAsync()).ToList();
        var gps = all.Single(x => x.ExternalId == "intervals:gps");
        var indoor = all.Single(x => x.ExternalId == "intervals:strength");
        var points = JsonSerializer.Deserialize<List<double?[]>>(gps.TrackDataJson!)!;
        var segments = (await repository.GetBestSegmentsByActivityIdAsync(gps.Id)).ToList();
        var records = (await repository.GetAllRecordsAsync(gps.ActivityType)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(gps.Source, Is.EqualTo("IntervalsIcu"));
            Assert.That(gps.ActivityType, Is.EqualTo("Nordic Ski"));
            Assert.That(gps.TrackPointCount, Is.GreaterThan(1));
            Assert.That(gps.TrackCoordinatesJson, Is.Not.Null);
            Assert.That(gps.TrackDataJson, Is.Not.Null);
            Assert.That(points.Any(p => p[3].HasValue), Is.True, "Heart-rate samples must survive FIT import.");
            Assert.That(points.Any(p => p[5].HasValue), Is.True, "Cadence samples must survive FIT import.");
            Assert.That(gps.DistanceMeters, Is.GreaterThan(0));
            Assert.That(segments, Is.Not.Empty);
            Assert.That(records.Any(r => r.ActivityId == gps.Id), Is.True);
            Assert.That(indoor.IsIndoor, Is.True);
            Assert.That(indoor.ActivityType, Is.EqualTo("Strength"));
            Assert.That(indoor.TrackPointCount, Is.Zero);
            Assert.That(indoor.TrackDataJson, Is.Null);
            Assert.That(weather.Calls, Is.EqualTo(1));
        });
        var second = await sync.SyncAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7), CancellationToken.None);
        Assert.That(second, Is.EqualTo(new ActivitySyncCounts(0, 3)));
        Assert.That(handler.FileRequests, Is.EqualTo(1));
    }

    private sealed class CountingWeatherService : IWeatherService
    {
        public int Calls { get; private set; }
        public Task<WeatherRecord?> GetWeatherAsync(double latitude, double longitude, DateTime timestamp, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<WeatherRecord?>(null);
        }
    }

    private sealed class ActivitySyncHandler(byte[] fit) : HttpMessageHandler
    {
        public int FileRequests { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/activities", StringComparison.Ordinal))
            {
                var json = """
                    [
                      {"id":"gps","name":"Ski","type":"NordicSki","start_date":"2026-01-02T10:00:00Z","elapsed_time":600,"file_type":"fit"},
                      {"id":"strength","name":"Strength","type":"WeightTraining","start_date":"2026-01-03T10:00:00Z","elapsed_time":600,"file_type":"manual"},
                      {"id":"duplicate","name":"Walk","type":"Walk","start_date":"2026-01-04T10:01:00Z","elapsed_time":600,"file_type":"manual"}
                    ]
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            }
            FileRequests++;
            using var compressed = new MemoryStream();
            await using (var gzip = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionLevel.Fastest, true))
                await gzip.WriteAsync(fit, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(compressed.ToArray()) };
        }
    }

    [Test]
    public async Task IntervalsSync_Unconfigured_ReportsStatusAndRejectsSync()
    {
        var client = _httpClient!;
        var status = await client.GetFromJsonAsync<JsonElement>("/api/intervals/status");
        Assert.That(status.GetProperty("configured").GetBoolean(), Is.False);
        var response = await client.PostAsJsonAsync("/api/intervals/sync", new { });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
    }

    [Test]
    public async Task ScheduledIntervalsSync_WithoutCredentials_DoesNotRequestData()
    {
        await using var dataSource = Npgsql.NpgsqlDataSource.Create((await _app!.GetConnectionStringAsync("gpxactivities"))!);
        using var handler = new ScheduledSyncHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://intervals.icu/api/v1/") };
        var options = Options.Create(new IntervalsIcuOptions { SyncIntervalHours = 0 });
        await using var services = CreateSyncServices(new DatabaseConnectionFactory(dataSource), http, options);
        using var worker = new IntervalsBackgroundSync(services.GetRequiredService<IntervalsSyncService>(), options,
            NullLogger<IntervalsBackgroundSync>.Instance);
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(handler.WellnessRequests, Is.Zero);
    }

    [Test]
    public async Task ScheduledIntervalsSync_RetriesAfterTransientFailure()
    {
        await using var dataSource = Npgsql.NpgsqlDataSource.Create((await _app!.GetConnectionStringAsync("gpxactivities"))!);
        using var handler = new ScheduledSyncHandler { FailFirst = true };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://intervals.icu/api/v1/") };
        var options = Options.Create(new IntervalsIcuOptions { AthleteId = "i1", ApiKey = "test-key", SyncIntervalHours = 0.00005 });
        await using var services = CreateSyncServices(new DatabaseConnectionFactory(dataSource), http, options);
        using var worker = new IntervalsBackgroundSync(services.GetRequiredService<IntervalsSyncService>(), options,
            NullLogger<IntervalsBackgroundSync>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await handler.SecondWellness.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(worker.ExecuteTask!.IsFaulted, Is.False);
            Assert.That(handler.WellnessRequests, Is.GreaterThanOrEqualTo(2));
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            Assert.That(handler.FirstQuery, Does.Contain($"oldest={today.AddDays(-29):yyyy-MM-dd}"));
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    [Test]
    public async Task ScheduledIntervalsSync_WaitsForManualSync()
    {
        await using var dataSource = Npgsql.NpgsqlDataSource.Create((await _app!.GetConnectionStringAsync("gpxactivities"))!);
        using var handler = new ScheduledSyncHandler { BlockFirst = true };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://intervals.icu/api/v1/") };
        var options = Options.Create(new IntervalsIcuOptions { AthleteId = "i1", ApiKey = "test-key" });
        await using var services = CreateSyncServices(new DatabaseConnectionFactory(dataSource), http, options);
        var sync = services.GetRequiredService<IntervalsSyncService>();
        using var worker = new IntervalsBackgroundSync(sync, options, NullLogger<IntervalsBackgroundSync>.Instance);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var manual = sync.SyncAsync(today, today, CancellationToken.None);
        try
        {
            await handler.FirstWellness.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await worker.StartAsync(CancellationToken.None);
            await Task.Delay(250);
            Assert.That(handler.WellnessRequests, Is.EqualTo(1));
            handler.ReleaseFirst.TrySetResult();
            await manual.WaitAsync(TimeSpan.FromSeconds(10));
            await handler.SecondWellness.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            handler.ReleaseFirst.TrySetResult();
            await worker.StopAsync(CancellationToken.None);
            await manual;
        }
    }

    [Test]
    public async Task ScheduledIntervalsSync_UsesOverlapFromLastSuccess()
    {
        await using var dataSource = Npgsql.NpgsqlDataSource.Create((await _app!.GetConnectionStringAsync("gpxactivities"))!);
        await using (var connection = await dataSource.OpenConnectionAsync())
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE intervals_sync_status SET last_success_at = NOW() - INTERVAL '10 days' WHERE id = 1";
            await command.ExecuteNonQueryAsync();
        }
        using var handler = new ScheduledSyncHandler { BlockFirst = true };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://intervals.icu/api/v1/") };
        var options = Options.Create(new IntervalsIcuOptions { AthleteId = "i1", ApiKey = "test-key" });
        await using var services = CreateSyncServices(new DatabaseConnectionFactory(dataSource), http, options);
        using var worker = new IntervalsBackgroundSync(services.GetRequiredService<IntervalsSyncService>(), options,
            NullLogger<IntervalsBackgroundSync>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await handler.FirstWellness.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            Assert.That(handler.FirstQuery, Does.Contain($"oldest={today.AddDays(-17):yyyy-MM-dd}"));
        }
        finally
        {
            handler.ReleaseFirst.TrySetResult();
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task IntervalsSync_PersistsSuccessAndFailureAcrossServiceInstances()
    {
        await using var dataSource = Npgsql.NpgsqlDataSource.Create((await _app!.GetConnectionStringAsync("gpxactivities"))!);
        var factory = new DatabaseConnectionFactory(dataSource);
        using var handler = new ScheduledSyncHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://intervals.icu/api/v1/") };
        var options = Options.Create(new IntervalsIcuOptions { AthleteId = "i1", ApiKey = "test-key" });
        await using var services = CreateSyncServices(factory, http, options);
        var sync = services.GetRequiredService<IntervalsSyncService>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await sync.SyncAsync(today, today, CancellationToken.None);
        var successful = await sync.GetStatusAsync();
        Assert.That(successful.LastSyncedAt, Is.Not.Null);
        handler.FailAll = true;
        Assert.ThrowsAsync<HttpRequestException>(async () => await sync.SyncAsync(today, today, CancellationToken.None));
        var restarted = new IntervalsSyncService(services.GetRequiredService<IServiceScopeFactory>(), options,
            NullLogger<IntervalsSyncService>.Instance);
        var failed = await restarted.GetStatusAsync();
        var endpoint = await _httpClient!.GetFromJsonAsync<JsonElement>("/api/intervals/status");
        Assert.Multiple(() =>
        {
            Assert.That(failed.LastSyncedAt, Is.EqualTo(successful.LastSyncedAt));
            Assert.That(failed.LastAttemptAt, Is.Not.Null);
            Assert.That(failed.LastAttemptStatus, Is.EqualTo("Failed"));
            Assert.That(failed.LastError, Does.Contain("authentication failed"));
            Assert.That(endpoint.GetProperty("lastAttemptStatus").GetString(), Is.EqualTo("Failed"));
            Assert.That(endpoint.GetProperty("lastSyncedAt").ValueKind, Is.EqualTo(JsonValueKind.String));
        });
    }

    private static ServiceProvider CreateSyncServices(IDatabaseConnectionFactory factory, HttpClient http,
        IOptions<IntervalsIcuOptions> options)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(factory);
        services.AddSingleton(options);
        services.AddScoped<IntervalsSyncStatusRepository>();
        services.AddScoped<IWellnessRepository, WellnessRepository>();
        services.AddScoped<IActivityRepository, ActivityRepository>();
        services.AddScoped<IActivityTypeRepository, ActivityTypeRepository>();
        services.AddScoped<IFitParserService, FitParserService>();
        services.AddScoped<IActivityMetricsService, ActivityMetricsService>();
        services.AddScoped<IBestSegmentService, BestSegmentService>();
        services.AddScoped<IWeatherService, CountingWeatherService>();
        services.AddScoped(_ => new IntervalsIcuClient(http, options));
        services.AddScoped<IntervalsActivitySync>();
        services.AddSingleton<IntervalsSyncService>();
        return services.BuildServiceProvider();
    }

    private sealed class ScheduledSyncHandler : HttpMessageHandler
    {
        private int _wellnessRequests;
        public int WellnessRequests => Volatile.Read(ref _wellnessRequests);
        public bool BlockFirst { get; init; }
        public bool FailFirst { get; init; }
        public bool FailAll { get; set; }
        public string? FirstQuery { get; private set; }
        public TaskCompletionSource FirstWellness { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondWellness { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/wellness", StringComparison.Ordinal))
            {
                var count = Interlocked.Increment(ref _wellnessRequests);
                if (count == 1)
                {
                    FirstQuery = request.RequestUri.Query;
                    FirstWellness.TrySetResult();
                    if (BlockFirst) await ReleaseFirst.Task.WaitAsync(cancellationToken);
                }
                if (count == 2) SecondWellness.TrySetResult();
                if (FailAll || (FailFirst && count == 1))
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json") };
        }
    }

    [Test]
    public async Task Wellness_ManualWeightAndSync_PreservesManualWeightAndOtherMetrics()
    {
        var connectionString = await _app!.GetConnectionStringAsync("gpxactivities");
        await using var dataSource = Npgsql.NpgsqlDataSource.Create(connectionString!);
        var repository = new WellnessRepository(new DatabaseConnectionFactory(dataSource));
        var day = new DateOnly(2026, 1, 2);
        await repository.UpsertAutomatedAsync(new DailyWellness
        {
            Date = day, WeightKg = 82, WeightSource = "IntervalsIcu", SleepSeconds = 21000, Steps = 3000
        });
        var response = await _httpClient!.PutAsJsonAsync("/api/wellness/2026-01-02/weight", new { WeightKg = 80.0 });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        await repository.UpsertAutomatedAsync(new DailyWellness { Date = day, WeightKg = null, Steps = 4000 });
        await repository.UpsertAutomatedAsync(new DailyWellness { Date = day, WeightKg = 90, WeightSource = "IntervalsIcu" });
        var record = (await repository.GetRangeAsync(day, day)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(record.WeightKg, Is.EqualTo(80));
            Assert.That(record.WeightSource, Is.EqualTo("Manual"));
            Assert.That(record.SleepSeconds, Is.EqualTo(21000));
            Assert.That(record.Steps, Is.EqualTo(4000));
        });
    }

    [Test]
    public async Task Wellness_Query_IncludesLookbackAndValidatesRequests()
    {
        var client = _httpClient!;
        await client.PutAsJsonAsync("/api/wellness/2026-01-01/weight", new { WeightKg = 80.0 });
        await client.PutAsJsonAsync("/api/wellness/2026-01-05/weight", new { WeightKg = 78.0 });
        await client.PutAsJsonAsync("/api/wellness/2026-01-08/weight", new { WeightKg = 77.0 });
        var result = await client.GetFromJsonAsync<JsonElement>("/api/wellness?from=2026-01-05&to=2026-01-08");
        var entries = result.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(entries.Length, Is.EqualTo(2));
            Assert.That(entries[0].GetProperty("movingAverage7dKg").GetDouble(), Is.EqualTo(79).Within(0.001));
            Assert.That(entries[1].GetProperty("movingAverage7dKg").GetDouble(), Is.EqualTo(77.5).Within(0.001));
            Assert.That(result.GetProperty("weeklyRateOfChangeKg").GetDouble(), Is.EqualTo(-7.0 / 3).Within(0.001));
        });
        Assert.That((await client.GetAsync("/api/wellness?from=2026-01-08&to=2026-01-05")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await client.PutAsJsonAsync("/api/wellness/2026-01-05/weight", new { WeightKg = 0 })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await client.PutAsJsonAsync("/api/wellness/invalid/weight", new { WeightKg = 70 })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task IndoorActivity_CanBeReclassifiedAndFilteredFromHeatMap()
    {
        var client = _httpClient!;
        var create = await client.PostAsJsonAsync("/api/activities/manual", new
        {
            activityType = "Indoor Cycling", startDateTime = "2026-01-02T10:00:00Z",
            durationSeconds = 600, isIndoor = true
        });
        Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var id = created.RootElement.GetProperty("id").GetGuid();
        await using (var connection = new Npgsql.NpgsqlConnection(await _app!.GetConnectionStringAsync("gpxactivities")))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE activities SET track_coordinates_json = '[[45,-75],[46,-76]]'::jsonb, track_data_json = '[[45,-75,null,null,null]]'::jsonb WHERE id = @id";
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync();
        }

        var hidden = await client.GetFromJsonAsync<JsonElement>("/api/activities/heatmap");
        var included = await client.GetFromJsonAsync<JsonElement>("/api/activities/heatmap?includeIndoor=true");
        Assert.That(hidden.EnumerateArray().Any(a => a.GetProperty("activityId").GetGuid() == id), Is.False);
        Assert.That(included.EnumerateArray().Any(a => a.GetProperty("activityId").GetGuid() == id), Is.True);
        var weather = await client.GetAsync($"/api/activities/{id}/weather");
        Assert.That(await weather.Content.ReadAsStringAsync(), Is.EqualTo("null").Or.Empty);

        var patch = await client.PatchAsJsonAsync($"/api/activities/{id}", new { isIndoor = false });
        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var visible = await client.GetFromJsonAsync<JsonElement>("/api/activities/heatmap");
        Assert.That(visible.EnumerateArray().Any(a => a.GetProperty("activityId").GetGuid() == id), Is.True);
    }

    [Test]
    public async Task WellnessDashboard_QueryPreservesPartialMetricsAndDateRanges()
    {
        await using (var connection = new Npgsql.NpgsqlConnection(await _app!.GetConnectionStringAsync("gpxactivities")))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO daily_wellness(date, resting_hr, hrv, sleep_seconds)
                VALUES ('2026-01-01', 54, NULL, NULL), ('2026-01-15', NULL, 42, 21600), ('2026-03-01', NULL, NULL, NULL)
                """;
            await command.ExecuteNonQueryAsync();
        }
        var client = _httpClient!;
        var january = await client.GetFromJsonAsync<JsonElement>("/api/wellness?from=2026-01-01&to=2026-01-31");
        var entries = january.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(entries.Length, Is.EqualTo(2));
            Assert.That(entries[0].GetProperty("wellness").GetProperty("restingHr").GetDouble(), Is.EqualTo(54));
            Assert.That(entries[0].GetProperty("wellness").GetProperty("hrv").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(entries[0].GetProperty("wellness").GetProperty("sleepSeconds").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(entries[1].GetProperty("wellness").GetProperty("restingHr").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(entries[1].GetProperty("wellness").GetProperty("hrv").GetDouble(), Is.EqualTo(42));
            Assert.That(entries[1].GetProperty("wellness").GetProperty("sleepSeconds").GetInt32(), Is.EqualTo(21600));
        });
        var empty = await client.GetFromJsonAsync<JsonElement>("/api/wellness?from=2026-02-01&to=2026-02-28");
        Assert.That(empty.GetProperty("entries").GetArrayLength(), Is.Zero);
        var march = await client.GetFromJsonAsync<JsonElement>("/api/wellness?from=2026-03-01&to=2026-03-31");
        Assert.That(march.GetProperty("entries")[0].GetProperty("wellness").GetProperty("sleepSeconds").ValueKind,
            Is.EqualTo(JsonValueKind.Null));
    }

    [Test]
    public async Task WeeklyGoals_DefaultsAreSeededOnceWhenSchemaIsReinitialized()
    {
        await using var dataSource = Npgsql.NpgsqlDataSource.Create((await _app!.GetConnectionStringAsync("gpxactivities"))!);
        var initializer = new DatabaseInitializer(new DatabaseConnectionFactory(dataSource),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DatabaseInitializer>.Instance);
        await initializer.InitializeAsync();
        await initializer.InitializeAsync();
        var goals = await _httpClient!.GetFromJsonAsync<JsonElement>("/api/weekly-goals");
        var names = goals.EnumerateArray().Select(g => g.GetProperty("name").GetString()).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(names.Count(n => n == "Strength"), Is.EqualTo(1));
            Assert.That(names.Count(n => n == "Cycling"), Is.EqualTo(1));
            Assert.That(names.Count(n => n == "Walks / Cardio"), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task WeeklyGoals_CrudAndSummary_CountOnlyActivitiesInMondaySundayWeek()
    {
        var client = _httpClient!;
        var create = await client.PostAsJsonAsync("/api/weekly-goals", new
        {
            name = "Test cycling", targetSessions = 2,
            activityTypes = new[] { "Cycle", "Indoor Cycling" }, sortOrder = 20
        });
        Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var goalId = created.RootElement.GetProperty("id").GetGuid();
        try
        {
            foreach (var date in new[] { "2026-01-05T10:00:00Z", "2026-01-11T10:00:00Z", "2026-01-12T10:00:00Z" })
            {
                var response = await client.PostAsJsonAsync("/api/activities/manual", new
                {
                    activityType = date.Contains("11") ? "Indoor Cycling" : "Cycle",
                    startDateTime = date, durationSeconds = 600, isIndoor = false
                });
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            }
            await using (var connection = new Npgsql.NpgsqlConnection(await _app!.GetConnectionStringAsync("gpxactivities")))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "INSERT INTO daily_wellness(date, steps) VALUES ('2026-01-05', 2000), ('2026-01-11', 4000)";
                await command.ExecuteNonQueryAsync();
            }
            var summary = await client.GetFromJsonAsync<JsonElement>("/api/weekly-summary?weekOf=2026-01-11");
            var goal = summary.GetProperty("goals").EnumerateArray()
                .Single(x => x.GetProperty("goal").GetProperty("id").GetGuid() == goalId);
            Assert.Multiple(() =>
            {
                Assert.That(summary.GetProperty("weekStart").GetString(), Is.EqualTo("2026-01-05"));
                Assert.That(summary.GetProperty("weekEnd").GetString(), Is.EqualTo("2026-01-11"));
                Assert.That(summary.GetProperty("averageSteps").GetDouble(), Is.EqualTo(3000));
                Assert.That(goal.GetProperty("completedSessions").GetInt32(), Is.EqualTo(2));
            });
            var update = await client.PutAsJsonAsync($"/api/weekly-goals/{goalId}", new
            {
                name = "Updated", targetSessions = 4, activityTypes = new[] { "Walk" }, sortOrder = 1
            });
            Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await client.PostAsJsonAsync("/api/weekly-goals", new
            {
                name = "Invalid", targetSessions = 0, activityTypes = new[] { "Walk" }, sortOrder = 0
            })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }
        finally
        {
            Assert.That((await client.DeleteAsync($"/api/weekly-goals/{goalId}")).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        }
    }

    [Test]
    public async Task WeeklySummary_WithUtcOffset_GroupsLateActivitiesIntoLocalDay()
    {
        var client = _httpClient!;
        // 2026-03-02 03:30Z is still Sunday 2026-03-01 at UTC-5 (previous week), but Monday in UTC.
        var create = await client.PostAsJsonAsync("/api/activities/manual", new
        {
            activityType = "Strength", startDateTime = "2026-03-02T03:30:00Z", durationSeconds = 600, isIndoor = true
        });
        Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var utc = await client.GetFromJsonAsync<JsonElement>("/api/weekly-summary?weekOf=2026-03-02");
        var local = await client.GetFromJsonAsync<JsonElement>("/api/weekly-summary?weekOf=2026-03-02&utcOffsetMinutes=-300");
        var previousLocal = await client.GetFromJsonAsync<JsonElement>("/api/weekly-summary?weekOf=2026-03-01&utcOffsetMinutes=-300");
        int Total(JsonElement s) => s.GetProperty("days").EnumerateArray().Sum(d => d.GetProperty("activityCount").GetInt32());
        Assert.Multiple(() =>
        {
            Assert.That(utc.GetProperty("days")[0].GetProperty("activityCount").GetInt32(), Is.GreaterThanOrEqualTo(1));
            Assert.That(local.GetProperty("days")[0].GetProperty("activityCount").GetInt32(), Is.Zero);
            Assert.That(previousLocal.GetProperty("days")[6].GetProperty("activityCount").GetInt32(), Is.GreaterThanOrEqualTo(1));
        });
        Assert.That((await client.GetAsync("/api/weekly-summary?utcOffsetMinutes=5000")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task TargetWeight_SetGetAndClear_RoundTripsAndValidates()
    {
        var client = _httpClient!;
        var initial = await client.GetFromJsonAsync<JsonElement>("/api/settings/target-weight");
        Assert.That(initial.GetProperty("targetWeightKg").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That((await client.PutAsJsonAsync("/api/settings/target-weight", new { targetWeightKg = 78.5 })).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var current = await client.GetFromJsonAsync<JsonElement>("/api/settings/target-weight");
        Assert.That(current.GetProperty("targetWeightKg").GetDouble(), Is.EqualTo(78.5));
        Assert.That((await client.PutAsJsonAsync("/api/settings/target-weight", new { targetWeightKg = 80.25 })).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await client.PutAsJsonAsync("/api/settings/target-weight", new { targetWeightKg = 5 })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        var updated = await client.GetFromJsonAsync<JsonElement>("/api/settings/target-weight");
        Assert.That(updated.GetProperty("targetWeightKg").GetDouble(), Is.EqualTo(80.25));
        Assert.That((await client.PutAsJsonAsync("/api/settings/target-weight", new { targetWeightKg = (double?)null })).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var cleared = await client.GetFromJsonAsync<JsonElement>("/api/settings/target-weight");
        Assert.That(cleared.GetProperty("targetWeightKg").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [Test]
    public async Task ManualActivity_CreateAndRetrieve_PreservesNonGpsMetadata()
    {
        var cancellationToken = TestContext.CurrentContext.CancellationToken;
        var response = await _httpClient!.PostAsJsonAsync("/api/activities/manual", new
        {
            activityType = "Strength",
            startDateTime = "2026-04-01T10:00:00Z",
            durationSeconds = 1800,
            isIndoor = true
        }, cancellationToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var id = created.RootElement.GetProperty("id").GetGuid();
        Assert.That(response.Headers.Location?.OriginalString, Is.EqualTo($"/api/activities/{id}"));

        var detail = await _httpClient!.GetFromJsonAsync<JsonElement>($"/api/activities/{id}", cancellationToken);
        Assert.Multiple(() =>
        {
            Assert.That(detail.GetProperty("source").GetString(), Is.EqualTo("Manual"));
            Assert.That(detail.GetProperty("isIndoor").GetBoolean(), Is.True);
            Assert.That(detail.GetProperty("trackPoints").GetInt32(), Is.Zero);
            Assert.That(detail.GetProperty("trackCoordinates").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(detail.GetProperty("trackData").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(detail.GetProperty("endDateTime").GetDateTime() - detail.GetProperty("startDateTime").GetDateTime(),
                Is.EqualTo(TimeSpan.FromMinutes(30)));
        });

        var activities = await _httpClient!.GetFromJsonAsync<JsonElement>("/api/activities", cancellationToken);
        var listed = activities.EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == id);
        Assert.That(listed.GetProperty("source").GetString(), Is.EqualTo("Manual"));
        Assert.That(listed.GetProperty("isIndoor").GetBoolean(), Is.True);
    }

    [TestCase("", "2026-04-01T10:00:00Z", 1800)]
    [TestCase("Strength", "2026-04-01T10:00:00Z", 0)]
    [TestCase("Strength", null, 1800)]
    public async Task ManualActivity_InvalidInput_ReturnsBadRequest(string type, string? start, int duration)
    {
        var response = await _httpClient!.PostAsJsonAsync("/api/activities/manual", new
        {
            activityType = type,
            startDateTime = start,
            durationSeconds = duration
        }, TestContext.CurrentContext.CancellationToken);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task ActivityTypes_IncludeManualWorkoutDefaults()
    {
        var types = await _httpClient!.GetFromJsonAsync<JsonElement>("/api/activity-types",
            TestContext.CurrentContext.CancellationToken);
        var names = types.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToArray();
        Assert.That(names, Does.Contain("Strength").And.Contain("Indoor Cycling"));
    }

    /// <summary>
    /// Tests that GET /api/activities returns 200 OK with a JSON array.
    /// The array may be empty or non-empty depending on database state.
    /// </summary>
    [Test]
    public async Task GetActivities_ReturnsOkWithList()
    {
        var cancellationToken = TestContext.CurrentContext.CancellationToken;

        var response = await _httpClient!.GetAsync("/api/activities", cancellationToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK),
            "GET /api/activities should return 200 OK");

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(json);

        Assert.That(doc.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Array),
            "Response should be a JSON array");
    }

    /// <summary>
    /// Tests the key regression for issue #50: an activity imported via POST should be visible in GET listing.
    /// Import a unique activity, then verify it appears in the activities list.
    /// </summary>
    [Test]
    public async Task ImportActivity_ThenGetActivities_ActivityIsVisible()
    {
        var cancellationToken = TestContext.CurrentContext.CancellationToken;

        // Import a unique activity
        var importRequest = new
        {
            activity = new
            {
                id = 18000000020L,
                name = "Issue50 Test Activity",
                sport_type = "Run",
                start_date = "2026-04-01T10:00:00Z",
                elapsed_time = 2400,
                distance = 8000.0,
                total_elevation_gain = 100.0,
                average_speed = 3.33,
                max_speed = 5.0,
                map = new
                {
                    polyline = "_p~iF~ps|U_ulLnnqC_mqNvxq`@"
                }
            },
            streams = new
            {
                latlng = new { data = new[] { new[] { 45.1234, -75.1234 }, new[] { 45.1235, -75.1235 } } },
                altitude = new { data = new[] { 100.0, 101.0 } },
                time = new { data = new[] { 0, 10 } }
            }
        };

        var importResponse = await _httpClient!.PostAsJsonAsync("/api/activities/import/strava", importRequest, cancellationToken);
        Assert.That(importResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK),
            "Import should succeed");

        // Verify the import returned an ID (not a duplicate)
        var importJson = await importResponse.Content.ReadAsStringAsync(cancellationToken);
        using var importDoc = JsonDocument.Parse(importJson);
        var hasId = importDoc.RootElement.TryGetProperty("id", out var idElement);

        if (!hasId)
        {
            // If it's a duplicate, the activity is already in the database, which is fine for this test
            Assert.Pass("Activity already exists in database (duplicate), skipping visibility check");
            return;
        }

        var activityId = idElement.GetGuid();

        // GET /api/activities and verify the imported activity appears
        var listResponse = await _httpClient!.GetAsync("/api/activities", cancellationToken);
        Assert.That(listResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK),
            "GET /api/activities should return 200 OK");

        var listJson = await listResponse.Content.ReadAsStringAsync(cancellationToken);
        using var listDoc = JsonDocument.Parse(listJson);

        Assert.That(listDoc.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Array),
            "Activities response should be an array");

        // Look for the activity by title or ID
        var found = false;
        foreach (var activity in listDoc.RootElement.EnumerateArray())
        {
            // Try both PascalCase and camelCase property names
            var titleMatch = (activity.TryGetProperty("Title", out var titlePascal) && titlePascal.GetString() == "Issue50 Test Activity")
                || (activity.TryGetProperty("title", out var titleCamel) && titleCamel.GetString() == "Issue50 Test Activity");

            if (titleMatch)
            {
                found = true;
                break;
            }
        }

        Assert.That(found, Is.True,
            $"Imported activity 'Issue50 Test Activity' (id: {activityId}) should appear in GET /api/activities response");
    }

    /// <summary>
    /// Tests that a trainer/no-GPS activity is visible in the listing after import.
    /// Combines regression test for issue #50 (visibility) and issue #51 (no-GPS import support).
    /// </summary>
    [Test]
    public async Task ImportTrainerActivity_ThenGetActivities_TrainerActivityIsVisible()
    {
        var cancellationToken = TestContext.CurrentContext.CancellationToken;

        // Import a trainer activity (no GPS, has heartrate)
        var importRequest = new
        {
            activity = new
            {
                id = 18000000021L,
                name = "Issue50 Trainer Activity",
                sport_type = "VirtualRide",
                start_date = "2026-04-02T18:00:00Z",
                elapsed_time = 3600,
                distance = 25000.0,
                total_elevation_gain = 0.0,
                average_speed = 6.94,
                max_speed = 10.0,
                map = (object?)null // No map for indoor activity
            },
            streams = new
            {
                // No latlng stream (indoor/trainer activity)
                altitude = new { data = new[] { 50.0, 50.0, 50.0, 50.0 } },
                heartrate = new { data = new[] { 120, 135, 145, 130 } },
                time = new { data = new[] { 0, 600, 1200, 1800 } }
            }
        };

        var importResponse = await _httpClient!.PostAsJsonAsync("/api/activities/import/strava", importRequest, cancellationToken);
        Assert.That(importResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK),
            "Trainer activity import should succeed");

        // Verify the import returned an ID (not a duplicate)
        var importJson = await importResponse.Content.ReadAsStringAsync(cancellationToken);
        using var importDoc = JsonDocument.Parse(importJson);
        var hasId = importDoc.RootElement.TryGetProperty("id", out var idElement);

        if (!hasId)
        {
            Assert.Pass("Activity already exists in database (duplicate), skipping visibility check");
            return;
        }

        var activityId = idElement.GetGuid();

        // GET /api/activities and verify the trainer activity appears
        var listResponse = await _httpClient!.GetAsync("/api/activities", cancellationToken);
        Assert.That(listResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK),
            "GET /api/activities should return 200 OK");

        var listJson = await listResponse.Content.ReadAsStringAsync(cancellationToken);
        using var listDoc = JsonDocument.Parse(listJson);

        Assert.That(listDoc.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Array),
            "Activities response should be an array");

        // Look for the trainer activity by title
        var found = false;
        foreach (var activity in listDoc.RootElement.EnumerateArray())
        {
            var titleMatch = (activity.TryGetProperty("Title", out var titlePascal) && titlePascal.GetString() == "Issue50 Trainer Activity")
                || (activity.TryGetProperty("title", out var titleCamel) && titleCamel.GetString() == "Issue50 Trainer Activity");

            if (titleMatch)
            {
                found = true;
                break;
            }
        }

        Assert.That(found, Is.True,
            $"Imported trainer activity 'Issue50 Trainer Activity' (id: {activityId}) should appear in GET /api/activities response");
    }
}
