using System.Text.Json;
using Dapper;
using my_gpx_activities.ApiService.Data;
using my_gpx_activities.ApiService.Models;
using my_gpx_activities.ApiService.Models.Merge;
using my_gpx_activities.ApiService.Models.Strava;
using my_gpx_activities.ApiService.Services;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 10 * 1024 * 1024; // 10MB
});

builder.AddServiceDefaults();
builder.AddNpgsqlDataSource("gpxactivities");

builder.Services.AddScoped<IDatabaseConnectionFactory, DatabaseConnectionFactory>();
builder.Services.AddScoped<IDatabaseInitializer, DatabaseInitializer>();
builder.Services.AddScoped<IActivityRepository, ActivityRepository>();
builder.Services.AddScoped<IActivityTypeRepository, ActivityTypeRepository>();
builder.Services.AddScoped<IWellnessRepository, WellnessRepository>();
builder.Services.AddScoped<WeeklyGoalRepository>();
builder.Services.Configure<IntervalsIcuOptions>(builder.Configuration.GetSection("IntervalsIcu"));
builder.Services.AddHttpClient<IntervalsIcuClient>(client =>
{
    client.BaseAddress = new Uri("https://intervals.icu/api/v1/");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton<IntervalsSyncService>();
builder.Services.AddScoped<IActivityMetricsService, ActivityMetricsService>();
builder.Services.AddScoped<IGpxParserService, GpxParserService>();
builder.Services.AddScoped<IFitParserService, FitParserService>();
builder.Services.AddScoped<ISmartMergeService, SmartMergeService>();
builder.Services.AddScoped<IStravaImportService, StravaImportService>();
builder.Services.AddScoped<IActivityMergeService, ActivityMergeService>();
builder.Services.AddScoped<IBestSegmentService, BestSegmentService>();
builder.Services.AddHttpClient<IWeatherService, OpenMeteoWeatherService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var dbInitializer = scope.ServiceProvider.GetRequiredService<IDatabaseInitializer>();
    await dbInitializer.InitializeAsync();
}

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

async Task PostImportProcessing(Guid activityId, string activityType, List<double?[]> pointsData,
    IWeatherService weatherService, IBestSegmentService bestSegmentService, IActivityRepository activityRepository,
    ILogger logger)
{
    try
    {
        var firstPoint = pointsData.FirstOrDefault(p => p.Length > 1 && p[0].HasValue && p[1].HasValue);
        var storedActivity = await activityRepository.GetActivityByIdAsync(activityId);
        if (storedActivity == null)
            throw new InvalidOperationException($"Activity {activityId} no longer exists.");
        if (firstPoint != null && !storedActivity.IsIndoor)
        {
            var ts = firstPoint.Length > 4 ? firstPoint[4] : null;
            var timestamp = ts.HasValue
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)ts.Value).DateTime
                : DateTime.UtcNow;
            var weather = await weatherService.GetWeatherAsync(firstPoint[0]!.Value, firstPoint[1]!.Value, timestamp);
            if (weather != null)
            {
                var weatherJson = JsonSerializer.Serialize(weather);
                await activityRepository.UpdateWeatherDataAsync(activityId, weatherJson);
            }
        }

        var segments = bestSegmentService.ComputeBestSegments(pointsData);
        if (segments.Count > 0)
        {
            foreach (var segment in segments)
                segment.ActivityId = activityId;
            await activityRepository.SaveBestSegmentsAsync(segments);
        }

        await activityRepository.RecalculateRecordsAsync(activityType);
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Post-import processing (weather/segments/records) failed for activity {ActivityId}", activityId);
    }
}

app.MapGet("/", () => "GPX Activities API is running. Use /api endpoints for activity management.");

async Task<WeeklyGoal?> CreateWeeklyGoalModel(Guid id, WeeklyGoalRequest request, IActivityTypeRepository types)
{
    var name = request.Name?.Trim();
    if (string.IsNullOrEmpty(name) || name.Length > 100 || request.TargetSessions <= 0 ||
        request.ActivityTypes is not { Length: > 0 } ||
        request.ActivityTypes.Any(string.IsNullOrWhiteSpace))
        return null;
    var available = (await types.GetAllActivityTypesAsync()).ToList();
    var mappedTypes = new List<string>();
    foreach (var requested in request.ActivityTypes)
    {
        var type = available.FirstOrDefault(t => string.Equals(t.Name, requested.Trim(), StringComparison.OrdinalIgnoreCase));
        if (type == null) return null;
        if (!mappedTypes.Contains(type.Name, StringComparer.OrdinalIgnoreCase)) mappedTypes.Add(type.Name);
    }
    return new WeeklyGoal
    {
        Id = id, Name = name, TargetSessions = request.TargetSessions,
        ActivityTypes = mappedTypes.ToArray(), SortOrder = request.SortOrder
    };
}

app.MapGet("/api/weekly-goals", async (WeeklyGoalRepository repository) =>
    Results.Ok(await repository.GetGoalsAsync()))
    .WithName("GetWeeklyGoals");

app.MapPost("/api/weekly-goals", async (WeeklyGoalRequest request, WeeklyGoalRepository repository, IActivityTypeRepository types) =>
{
    var goal = await CreateWeeklyGoalModel(Guid.NewGuid(), request, types);
    if (goal == null) return Results.BadRequest("Provide a name, positive target and existing activity types.");
    await repository.CreateAsync(goal);
    return Results.Created($"/api/weekly-goals/{goal.Id}", goal);
}).WithName("CreateWeeklyGoal");

app.MapPut("/api/weekly-goals/{id:guid}", async (Guid id, WeeklyGoalRequest request, WeeklyGoalRepository repository, IActivityTypeRepository types) =>
{
    var goal = await CreateWeeklyGoalModel(id, request, types);
    if (goal == null) return Results.BadRequest("Provide a name, positive target and existing activity types.");
    return await repository.UpdateAsync(goal) ? Results.Ok(goal) : Results.NotFound();
}).WithName("UpdateWeeklyGoal");

app.MapDelete("/api/weekly-goals/{id:guid}", async (Guid id, WeeklyGoalRepository repository) =>
    await repository.DeleteAsync(id) ? Results.NoContent() : Results.NotFound())
    .WithName("DeleteWeeklyGoal");

app.MapGet("/api/weekly-summary", async (string? weekOf, WeeklyGoalRepository goals, IWellnessRepository wellness) =>
{
    var date = DateOnly.FromDateTime(DateTime.UtcNow);
    if (weekOf != null && !DateOnly.TryParseExact(weekOf, "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date))
        return Results.BadRequest("weekOf must be a date in yyyy-MM-dd format.");
    var start = WeeklyRhythm.GetWeekStart(date);
    if (start.DayNumber > DateOnly.MaxValue.DayNumber - 7)
        return Results.BadRequest("The requested week is outside the supported date range.");
    var end = start.AddDays(6);
    var summary = WeeklyRhythm.Summarize(start, await goals.GetGoalsAsync(),
        await goals.GetActivityCountsAsync(start, end), await wellness.GetRangeAsync(start, end));
    return Results.Ok(summary);
}).WithName("GetWeeklySummary");
app.MapGet("/api/intervals/status", (IntervalsSyncService sync) => Results.Ok(sync.GetStatus()))
    .WithName("GetIntervalsSyncStatus");

app.MapPost("/api/intervals/sync", async (IntervalsSyncRequest request, IntervalsSyncService sync, CancellationToken cancellationToken) =>
{
    if (!sync.Configured)
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            detail: "Configure IntervalsIcu:AthleteId and IntervalsIcu:ApiKey before syncing.");
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var from = request.From ?? today.AddDays(-29);
    var to = request.To ?? today;
    if (from > to || to > today)
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Choose an ordered date range ending no later than today.");
    try
    {
        return Results.Ok(await sync.SyncAsync(from, to, cancellationToken));
    }
    catch (HttpRequestException ex)
    {
        app.Logger.LogWarning("Intervals.icu request failed with status {StatusCode}", ex.StatusCode);
        return Results.Problem(statusCode: StatusCodes.Status502BadGateway, detail: "Intervals.icu could not be reached or rejected the configured credentials.");
    }
    catch (Exception ex) when (ex is JsonException or InvalidDataException)
    {
        app.Logger.LogWarning(ex, "Intervals.icu returned an invalid wellness response");
        return Results.Problem(statusCode: StatusCodes.Status502BadGateway, detail: "Intervals.icu returned invalid wellness data.");
    }
})
.WithName("SyncIntervalsWellness");

app.MapPut("/api/wellness/{date}/weight", async (string date, ManualWeightRequest request, IWellnessRepository repository) =>
{
    if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var day) || day > DateOnly.FromDateTime(DateTime.UtcNow) ||
        !double.IsFinite(request.WeightKg) || request.WeightKg <= 0 || request.WeightKg > 500)
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
            detail: "Provide a valid date no later than today and a weight greater than 0 and at most 500 kg.");

    await repository.UpsertManualWeightAsync(day, request.WeightKg);
    return Results.NoContent();
})
.WithName("LogWeight");

app.MapGet("/api/wellness", async (string? from, string? to, IWellnessRepository repository) =>
{
    if (!DateOnly.TryParseExact(from, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var start) ||
        !DateOnly.TryParseExact(to, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var end) || start > end)
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
            detail: "Provide a valid from and to date in yyyy-MM-dd format, with from no later than to.");

    var lookback = DateOnly.FromDayNumber(Math.Max(0, start.DayNumber - 6));
    var records = await repository.GetRangeAsync(lookback, end);
    return Results.Ok(WeightTrend.Calculate(records, start, end));
})
.WithName("GetWellnessTrend");

app.MapGet("/api/activity-types", async (IActivityTypeRepository repository) =>
{
    var activityTypes = await repository.GetAllActivityTypesAsync();
    return Results.Ok(activityTypes);
})
.WithName("GetActivityTypes");

app.MapPost("/api/activities/manual", async (ManualActivityRequest request, IActivityRepository repository,
    IActivityTypeRepository typeRepository) =>
{
    var typeName = request.ActivityType?.Trim();
    var title = request.Title?.Trim();
    if (string.IsNullOrEmpty(typeName) || typeName.Length > 50 ||
        request.StartDateTime is null || request.StartDateTime == DateTimeOffset.MinValue ||
        request.DurationSeconds <= 0 || title?.Length > 200 ||
        request.StartDateTime.Value.UtcDateTime > DateTime.MaxValue.AddSeconds(-request.DurationSeconds))
    {
        return Results.BadRequest("A valid activity type, start date, and positive duration are required.");
    }

    var existingType = await typeRepository.GetActivityTypeByNameAsync(typeName);
    if (existingType == null)
    {
        await typeRepository.CreateActivityTypeAsync(new ActivityType
        {
            Name = typeName,
            Icon = "directions_run",
            Color = "#888888"
        });
    }

    var start = request.StartDateTime.Value.UtcDateTime;
    var activity = new Activity
    {
        Title = string.IsNullOrWhiteSpace(title) ? $"{typeName} {start:yyyy-MM-dd}" : title,
        ActivityType = existingType?.Name ?? typeName,
        StartDateTime = start,
        EndDateTime = start.AddSeconds(request.DurationSeconds),
        Source = "Manual",
        IsIndoor = request.IsIndoor
    };
    await repository.CreateActivityAsync(activity);
    try
    {
        await repository.RecalculateRecordsAsync(activity.ActivityType);
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Record calculation failed for manual activity {ActivityId}", activity.Id);
    }
    return Results.Created($"/api/activities/{activity.Id}", new
    {
        activity.Id, activity.Title, activity.StartDateTime, activity.EndDateTime,
        activity.ActivityType, activity.Source, activity.IsIndoor,
        activity.DistanceMeters, activity.ElevationGainMeters, activity.ElevationLossMeters,
        activity.AverageSpeedMs, activity.MaxSpeedMs, TrackPoints = activity.TrackPointCount,
        activity.CreatedAt, TrackCoordinates = (double[][]?)null, TrackData = (double?[][]?)null
    });
})
.WithName("CreateManualActivity")
.WithDescription("Create an activity without GPS data");

app.MapPost("/api/activities/import", async (HttpRequest request, IGpxParserService gpxParser, IFitParserService fitParser,
    IActivityMetricsService metricsService, IActivityRepository activityRepository, IWeatherService weatherService, IBestSegmentService bestSegmentService) =>
{
    try
    {
        var form = await request.ReadFormAsync();
        var file = form.Files.GetFile("file");

        if (file == null || file.Length == 0)
        {
            return Results.BadRequest("No file provided");
        }

        var isGpx = file.FileName.EndsWith(".gpx", StringComparison.OrdinalIgnoreCase);
        var isFit = file.FileName.EndsWith(".fit", StringComparison.OrdinalIgnoreCase);

        if (!isGpx && !isFit)
        {
            return Results.BadRequest("File must be a .gpx or .fit file");
        }

        Activity? activity;
        List<double?[]> trackData;

        if (isGpx)
        {
            await using var stream = file.OpenReadStream();
            var activityData = await gpxParser.ParseGpxAsync(stream);

            var trackCoordinates = activityData.TrackPoints
                .Select(tp => new[] { tp.Latitude, tp.Longitude })
                .ToList();

            trackData = activityData.TrackPoints
                .Select(tp => new double?[]
                {
                    tp.Latitude,
                    tp.Longitude,
                    tp.Elevation,
                    tp.HeartRate,
                    tp.Time.HasValue ? (double?)new DateTimeOffset(tp.Time.Value).ToUnixTimeMilliseconds() : null,
                    tp.Cadence
                })
                .ToList();

            activity = new Activity
            {
                Id = Guid.NewGuid(),
                Title = activityData.Title,
                StartDateTime = activityData.StartDateTime,
                EndDateTime = activityData.EndDateTime,
                ActivityType = activityData.ActivityType,
                DistanceMeters = activityData.DistanceMeters,
                ElevationGainMeters = activityData.ElevationGainMeters,
                ElevationLossMeters = activityData.ElevationLossMeters,
                AverageSpeedMs = activityData.AverageSpeedMs,
                MaxSpeedMs = activityData.MaxSpeedMs,
                TrackPointCount = activityData.TrackPoints.Count,
                TrackCoordinatesJson = JsonSerializer.Serialize(trackCoordinates),
                TrackDataJson = JsonSerializer.Serialize(trackData),
                CreatedAt = DateTime.UtcNow
            };

            await activityRepository.CreateActivityAsync(activity);
            await PostImportProcessing(activity.Id, activity.ActivityType, trackData, weatherService, bestSegmentService, activityRepository, app.Logger);
        }
        else // FIT
        {
            await using var stream = file.OpenReadStream();
            var fitPoints = await fitParser.ParseFitAsync(stream);

            var trackCoordinates = fitPoints
                .Where(p => p.Latitude.HasValue && p.Longitude.HasValue)
                .Select(p => new[] { p.Latitude!.Value, p.Longitude!.Value })
                .ToList();

            trackData = fitPoints
                .Select(p => new double?[]
                {
                    p.Latitude,
                    p.Longitude,
                    p.Elevation,
                    p.HeartRate,
                    (double?)new DateTimeOffset(p.Timestamp).ToUnixTimeMilliseconds(),
                    p.Cadence
                })
                .ToList();

            var first = fitPoints.First();
            var last = fitPoints.Last();
            var title = Path.GetFileNameWithoutExtension(file.FileName);

            var validPoints = fitPoints
                .Where(p => p.Latitude.HasValue && p.Longitude.HasValue)
                .ToList();

            var metrics = validPoints.Count >= 2
                ? metricsService.CalculateMetrics(
                    validPoints.Select(p => p.Latitude!.Value).ToList(),
                    validPoints.Select(p => p.Longitude!.Value).ToList(),
                    validPoints.Select(p => p.Elevation).ToList(),
                    validPoints.Select(p => p.Timestamp).ToList())
                : new ActivityMetricsResult();

            var activityType = fitPoints.FirstOrDefault(p => p.Sport != null)?.Sport ?? "Unknown";

            activity = new Activity
            {
                Id = Guid.NewGuid(),
                Title = title,
                StartDateTime = first.Timestamp,
                EndDateTime = last.Timestamp,
                ActivityType = activityType,
                DistanceMeters = metrics.DistanceMeters,
                ElevationGainMeters = metrics.ElevationGainMeters,
                ElevationLossMeters = metrics.ElevationLossMeters,
                AverageSpeedMs = metrics.AverageSpeedMs,
                MaxSpeedMs = metrics.MaxSpeedMs,
                TrackPointCount = fitPoints.Count,
                TrackCoordinatesJson = JsonSerializer.Serialize(trackCoordinates),
                TrackDataJson = JsonSerializer.Serialize(trackData),
                CreatedAt = DateTime.UtcNow
            };

            await activityRepository.CreateActivityAsync(activity);
            await PostImportProcessing(activity.Id, activity.ActivityType, trackData, weatherService, bestSegmentService, activityRepository, app.Logger);
        }

        var response = new
        {
            activity.Id,
            activity.Title,
            activity.StartDateTime,
            activity.EndDateTime,
            activity.ActivityType,
            activity.DistanceMeters,
            activity.ElevationGainMeters,
            activity.ElevationLossMeters,
            activity.AverageSpeedMs,
            activity.MaxSpeedMs,
            TrackPoints = activity.TrackPointCount,
            activity.CreatedAt
        };

        return Results.Created($"/api/activities/{activity.Id}", response);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Error processing file during import");
        return Results.Problem("An error occurred while processing the file. Please try again.");
    }
})
.WithName("ImportGpxActivity");

app.MapPost("/api/activities/import/batch", async (HttpRequest request, IGpxParserService gpxParser, IFitParserService fitParser,
    IActivityMetricsService metricsService, IActivityRepository activityRepository, IWeatherService weatherService, IBestSegmentService bestSegmentService) =>
{
    try
    {
        var form = await request.ReadFormAsync();
        var files = form.Files.GetFiles("file");

        if (files == null || files.Count == 0)
        {
            return Results.BadRequest("No files provided");
        }

        var results = new List<object>();
        var tasks = files.Select(async file =>
        {
            var result = new
            {
                FileName = file.FileName,
                Success = false,
                ErrorMessage = (string?)null,
                Activity = (object?)null
            };

            try
            {
                var isGpx = file.FileName.EndsWith(".gpx", StringComparison.OrdinalIgnoreCase);
                var isFit = file.FileName.EndsWith(".fit", StringComparison.OrdinalIgnoreCase);

                if (!isGpx && !isFit)
                {
                    return result with { ErrorMessage = "File must be a .gpx or .fit file" };
                }

                await using var stream = file.OpenReadStream();

                List<double[]>? trackCoordinates;
                List<double?[]>? trackData;
                Activity? activity;

                if (isGpx)
                {
                    var activityData = await gpxParser.ParseGpxAsync(stream);

                    trackCoordinates = activityData.TrackPoints
                        .Select(tp => new[] { tp.Latitude, tp.Longitude })
                        .ToList();

                    trackData = activityData.TrackPoints
                        .Select(tp => new double?[]
                        {
                            tp.Latitude,
                            tp.Longitude,
                            tp.Elevation,
                            tp.HeartRate,
                            tp.Time.HasValue ? (double?)new DateTimeOffset(tp.Time.Value).ToUnixTimeMilliseconds() : null,
                            tp.Cadence
                        })
                        .ToList();

                    activity = new Activity
                    {
                        Id = Guid.NewGuid(),
                        Title = activityData.Title,
                        StartDateTime = activityData.StartDateTime,
                        EndDateTime = activityData.EndDateTime,
                        ActivityType = activityData.ActivityType,
                        DistanceMeters = activityData.DistanceMeters,
                        ElevationGainMeters = activityData.ElevationGainMeters,
                        ElevationLossMeters = activityData.ElevationLossMeters,
                        AverageSpeedMs = activityData.AverageSpeedMs,
                        MaxSpeedMs = activityData.MaxSpeedMs,
                        TrackPointCount = activityData.TrackPoints.Count,
                        TrackCoordinatesJson = JsonSerializer.Serialize(trackCoordinates),
                        TrackDataJson = JsonSerializer.Serialize(trackData),
                        CreatedAt = DateTime.UtcNow
                    };
                }
                else // FIT
                {
                    var fitPoints = await fitParser.ParseFitAsync(stream);

                    trackCoordinates = fitPoints
                        .Where(p => p.Latitude.HasValue && p.Longitude.HasValue)
                        .Select(p => new[] { p.Latitude!.Value, p.Longitude!.Value })
                        .ToList();

                    trackData = fitPoints
                        .Select(p => new double?[]
                        {
                            p.Latitude,
                            p.Longitude,
                            p.Elevation,
                            p.HeartRate,
                            (double?)new DateTimeOffset(p.Timestamp).ToUnixTimeMilliseconds(),
                            p.Cadence
                        })
                        .ToList();

                    var first = fitPoints.First();
                    var last = fitPoints.Last();
                    var title = Path.GetFileNameWithoutExtension(file.FileName);

                    var validPoints = fitPoints
                        .Where(p => p.Latitude.HasValue && p.Longitude.HasValue)
                        .ToList();

                    var metrics = validPoints.Count >= 2
                        ? metricsService.CalculateMetrics(
                            validPoints.Select(p => p.Latitude!.Value).ToList(),
                            validPoints.Select(p => p.Longitude!.Value).ToList(),
                            validPoints.Select(p => p.Elevation).ToList(),
                            validPoints.Select(p => p.Timestamp).ToList())
                        : new ActivityMetricsResult();

                    var activityType = fitPoints.FirstOrDefault(p => p.Sport != null)?.Sport ?? "Unknown";

                    activity = new Activity
                    {
                        Id = Guid.NewGuid(),
                        Title = title,
                        StartDateTime = first.Timestamp,
                        EndDateTime = last.Timestamp,
                        ActivityType = activityType,
                        DistanceMeters = metrics.DistanceMeters,
                        ElevationGainMeters = metrics.ElevationGainMeters,
                        ElevationLossMeters = metrics.ElevationLossMeters,
                        AverageSpeedMs = metrics.AverageSpeedMs,
                        MaxSpeedMs = metrics.MaxSpeedMs,
                        TrackPointCount = fitPoints.Count,
                        TrackCoordinatesJson = JsonSerializer.Serialize(trackCoordinates),
                        TrackDataJson = JsonSerializer.Serialize(trackData),
                        CreatedAt = DateTime.UtcNow
                    };
                }

                await activityRepository.CreateActivityAsync(activity);
                await PostImportProcessing(activity.Id, activity.ActivityType, trackData!, weatherService, bestSegmentService, activityRepository, app.Logger);

                var activityResponse = new
                {
                    activity.Id,
                    activity.Title,
                    activity.StartDateTime,
                    activity.EndDateTime,
                    activity.ActivityType,
                    activity.DistanceMeters,
                    activity.ElevationGainMeters,
                    activity.ElevationLossMeters,
                    activity.AverageSpeedMs,
                    activity.MaxSpeedMs,
                    TrackPoints = activity.TrackPointCount,
                    activity.CreatedAt,
                    TrackCoordinates = trackCoordinates,
                    TrackData = trackData
                };

                return result with { Success = true, Activity = activityResponse };
            }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Error processing file {FileName} in batch import", file.FileName);
                return result with { ErrorMessage = "An error occurred while processing this file." };
            }
        });

        var processedResults = await Task.WhenAll(tasks);
        var successCount = processedResults.Count(r => r.Success);
        var totalCount = processedResults.Length;

        var batchResponse = new
        {
            TotalFiles = totalCount,
            SuccessCount = successCount,
            FailureCount = totalCount - successCount,
            Results = processedResults
        };

        return Results.Ok(batchResponse);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Error processing batch import request");
        return Results.Problem("An error occurred while processing the batch import. Please try again.");
    }
})
.WithName("BatchImportGpxActivities")
.WithDescription("Import multiple GPX or FIT files in a single request");

app.MapPost("/api/activities/smart-merge", async (HttpRequest request, ISmartMergeService smartMerge) =>
{
    try
    {
        var form = await request.ReadFormAsync();
        var gpxFile = form.Files.GetFile("gpx");
        var fitFile = form.Files.GetFile("fit");

        if (gpxFile == null || gpxFile.Length == 0)
            return Results.BadRequest("No GPX file provided (field: 'gpx').");

        if (fitFile == null || fitFile.Length == 0)
            return Results.BadRequest("No FIT file provided (field: 'fit').");

        if (!gpxFile.FileName.EndsWith(".gpx", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest("The 'gpx' file must have a .gpx extension.");

        if (!fitFile.FileName.EndsWith(".fit", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest("The 'fit' file must have a .fit extension.");

        await using var gpxStream = gpxFile.OpenReadStream();
        await using var fitStream = fitFile.OpenReadStream();

        var mergedGpx = await smartMerge.MergeAsync(gpxStream, fitStream);

        return Results.Content(mergedGpx, "application/gpx+xml", System.Text.Encoding.UTF8);
    }
    catch (InvalidDataException ex)
    {
        app.Logger.LogWarning(ex, "Invalid file format");
        return Results.BadRequest("Invalid file format. Please ensure both files are valid GPX and FIT files.");
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Error merging GPX and FIT files");
        return Results.Problem("An error occurred while merging the files. Please try again.");
    }
})
.WithName("SmartMergeGpxFit")
.WithDescription("Merge a GPX file with a FIT file, enriching trackpoints with heart-rate data matched by timestamp.");

app.MapPost("/api/activities/smart-merge/import", async (HttpRequest request, ISmartMergeService smartMerge, IGpxParserService gpxParser,
    IActivityRepository activityRepository, IWeatherService weatherService, IBestSegmentService bestSegmentService) =>
{
    try
    {
        var form = await request.ReadFormAsync();
        var gpxFile = form.Files.GetFile("gpx");
        var fitFile = form.Files.GetFile("fit");

        if (gpxFile == null || gpxFile.Length == 0)
            return Results.BadRequest("No GPX file provided (field: 'gpx').");

        if (fitFile == null || fitFile.Length == 0)
            return Results.BadRequest("No FIT file provided (field: 'fit').");

        if (!gpxFile.FileName.EndsWith(".gpx", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest("The 'gpx' file must have a .gpx extension.");

        if (!fitFile.FileName.EndsWith(".fit", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest("The 'fit' file must have a .fit extension.");

        await using var gpxStream = gpxFile.OpenReadStream();
        await using var fitStream = fitFile.OpenReadStream();

        var mergedGpx = await smartMerge.MergeAsync(gpxStream, fitStream);

        await using var mergedStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(mergedGpx));
        var activityData = await gpxParser.ParseGpxAsync(mergedStream);

        var trackCoordinates = activityData.TrackPoints
            .Select(tp => new[] { tp.Latitude, tp.Longitude })
            .ToList();

        var trackData = activityData.TrackPoints
            .Select(tp => new double?[]
            {
                tp.Latitude,
                tp.Longitude,
                tp.Elevation,
                tp.HeartRate,
                tp.Time.HasValue ? (double?)new DateTimeOffset(tp.Time.Value).ToUnixTimeMilliseconds() : null,
                tp.Cadence
            })
            .ToList();

        var activity = new Activity
        {
            Id = Guid.NewGuid(),
            Title = activityData.Title,
            StartDateTime = activityData.StartDateTime,
            EndDateTime = activityData.EndDateTime,
            ActivityType = activityData.ActivityType,
            DistanceMeters = activityData.DistanceMeters,
            ElevationGainMeters = activityData.ElevationGainMeters,
            ElevationLossMeters = activityData.ElevationLossMeters,
            AverageSpeedMs = activityData.AverageSpeedMs,
            MaxSpeedMs = activityData.MaxSpeedMs,
            TrackPointCount = activityData.TrackPoints.Count,
            TrackCoordinatesJson = JsonSerializer.Serialize(trackCoordinates),
            TrackDataJson = JsonSerializer.Serialize(trackData),
            CreatedAt = DateTime.UtcNow
        };

        await activityRepository.CreateActivityAsync(activity);
        await PostImportProcessing(activity.Id, activity.ActivityType, trackData, weatherService, bestSegmentService, activityRepository, app.Logger);

        var response = new
        {
            activity.Id,
            activity.Title,
            activity.StartDateTime,
            activity.EndDateTime,
            activity.ActivityType,
            activity.DistanceMeters,
            activity.ElevationGainMeters,
            activity.ElevationLossMeters,
            activity.AverageSpeedMs,
            activity.MaxSpeedMs,
            TrackPoints = activity.TrackPointCount,
            activity.CreatedAt,
            TrackCoordinates = trackCoordinates,
            TrackData = trackData
        };

        return Results.Created($"/api/activities/{activity.Id}", response);
    }
    catch (InvalidDataException ex)
    {
        app.Logger.LogWarning(ex, "Invalid file format");
        return Results.BadRequest("Invalid file format. Please ensure both files are valid GPX and FIT files.");
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Error processing smart merge import");
        return Results.Problem("An error occurred while processing the files. Please try again.");
    }
})
.WithName("SmartMergeAndImportActivity")
.WithDescription("Merge a GPX file with a FIT file to enrich heart-rate data, then save as a new activity");

app.MapPost("/api/activities/import/strava", async (
    StravaImportRequest request,
    IStravaImportService stravaImportService,
    IWeatherService weatherService,
    IBestSegmentService bestSegmentService,
    IActivityRepository activityRepository,
    Npgsql.NpgsqlDataSource dataSource) =>
{
    try
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        var result = await stravaImportService.ImportAsync(request.Activity, request.Streams, conn);

        if (result.IsSuccess && result.TrackData != null && result.TrackData.Count > 0 && result.ActivityId.HasValue)
        {
            await PostImportProcessing(
                result.ActivityId.Value,
                result.ActivityType ?? "Unknown",
                result.TrackData,
                weatherService, bestSegmentService, activityRepository, app.Logger);
        }

        if (result.IsSuccess)
        {
            return Results.Ok(new { id = result.ActivityId });
        }
        else
        {
            return Results.Ok(new { duplicate = true, message = result.Message });
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Error importing Strava activity");
        return Results.Problem("An error occurred while importing the Strava activity. Please try again.");
    }
})
.WithName("ImportStravaActivity")
.WithDescription("Import a Strava activity from JSON envelope containing activity and optional streams data");

app.MapGet("/api/activities", async (IActivityRepository repository) =>
{
    var activities = await repository.GetAllActivitiesAsync();

    var response = activities.Select(a => new
    {
        a.Id,
        a.Title,
        a.StartDateTime,
        a.EndDateTime,
        a.ActivityType,
        a.Source,
        a.IsIndoor,
        a.DistanceMeters,
        a.ElevationGainMeters,
        a.ElevationLossMeters,
        a.AverageSpeedMs,
        a.MaxSpeedMs,
        TrackPoints = a.TrackPointCount,
        a.CreatedAt
    }).ToList();

    return Results.Ok(response);
})
.WithName("GetActivities");

app.MapGet("/api/activities/{id}", async (Guid id, IActivityRepository repository, IWeatherService weatherService) =>
{
    var activity = await repository.GetActivityByIdAsync(id);

    if (activity == null)
    {
        return Results.NotFound();
    }

    // Lazy backfill weather data for activities imported before this feature
    if (!activity.IsIndoor && string.IsNullOrEmpty(activity.WeatherDataJson) && activity.TrackDataJson != null)
    {
        try
        {
            var backfillTrackData = JsonSerializer.Deserialize<List<double?[]>>(activity.TrackDataJson);
            if (backfillTrackData != null)
            {
                var firstPoint = backfillTrackData.FirstOrDefault(p => p.Length > 1 && p[0].HasValue && p[1].HasValue);
                if (firstPoint != null)
                {
                    var ts = firstPoint.Length > 4 ? firstPoint[4] : null;
                    var timestamp = ts.HasValue
                        ? DateTimeOffset.FromUnixTimeMilliseconds((long)ts.Value).DateTime
                        : DateTime.UtcNow;
                    var weather = await weatherService.GetWeatherAsync(firstPoint[0]!.Value, firstPoint[1]!.Value, timestamp);
                    if (weather != null)
                    {
                        activity.WeatherDataJson = JsonSerializer.Serialize(weather);
                        await repository.UpdateWeatherDataAsync(activity.Id, activity.WeatherDataJson);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "Weather backfill failed for activity {ActivityId}", id);
        }
    }

    List<double[]>? trackCoordinates = null;
    if (!string.IsNullOrEmpty(activity.TrackCoordinatesJson))
    {
        trackCoordinates = JsonSerializer.Deserialize<List<double[]>>(activity.TrackCoordinatesJson);
    }

    List<double?[]>? trackData = null;
    if (!string.IsNullOrEmpty(activity.TrackDataJson))
    {
        trackData = JsonSerializer.Deserialize<List<double?[]>>(activity.TrackDataJson);
    }

    WeatherRecord? weatherData = null;
    if (!string.IsNullOrEmpty(activity.WeatherDataJson))
    {
        weatherData = JsonSerializer.Deserialize<WeatherRecord>(activity.WeatherDataJson);
    }

    var response = new
    {
        activity.Id,
        activity.Title,
        activity.StartDateTime,
        activity.EndDateTime,
        activity.ActivityType,
        activity.Source,
        activity.IsIndoor,
        activity.DistanceMeters,
        activity.ElevationGainMeters,
        activity.ElevationLossMeters,
        activity.AverageSpeedMs,
        activity.MaxSpeedMs,
        TrackPoints = activity.TrackPointCount,
        activity.CreatedAt,
        TrackCoordinates = trackCoordinates,
        TrackData = trackData,
        Weather = weatherData
    };

    return Results.Ok(response);
})
.WithName("GetActivity");

app.MapPatch("/api/activities/{id}", async (Guid id, UpdateActivityRequest request, IActivityRepository repository) =>
{
    var updated = await repository.UpdateActivityPartialAsync(id, request.Title, request.ActivityType, request.IsIndoor);
    if (updated == null) return Results.NotFound();

    List<double[]>? trackCoordinates = null;
    if (!string.IsNullOrEmpty(updated.TrackCoordinatesJson))
        trackCoordinates = JsonSerializer.Deserialize<List<double[]>>(updated.TrackCoordinatesJson);

    List<double?[]>? trackData = null;
    if (!string.IsNullOrEmpty(updated.TrackDataJson))
        trackData = JsonSerializer.Deserialize<List<double?[]>>(updated.TrackDataJson);

    var response = new
    {
        updated.Id,
        updated.Title,
        updated.StartDateTime,
        updated.EndDateTime,
        updated.ActivityType,
        updated.Source,
        updated.IsIndoor,
        updated.DistanceMeters,
        updated.ElevationGainMeters,
        updated.ElevationLossMeters,
        updated.AverageSpeedMs,
        updated.MaxSpeedMs,
        TrackPoints = updated.TrackPointCount,
        updated.CreatedAt,
        TrackCoordinates = trackCoordinates,
        TrackData = trackData
    };

    return Results.Ok(response);
})
.WithName("PatchActivity")
.WithDescription("Partially update an activity's title and/or sport type");

app.MapDelete("/api/activities/{id}", async (Guid id, IActivityRepository repository) =>
{
    var deleted = await repository.DeleteActivityAsync(id);
    return deleted ? Results.NoContent() : Results.NotFound();
})
.WithName("DeleteActivity");

app.MapGet("/api/statistics/by-sport", async (IActivityRepository repository) =>
{
    var statistics = await repository.GetStatisticsBySportAsync();
    return Results.Ok(statistics);
})
.WithName("GetStatisticsBySport")
.WithDescription("Get aggregated statistics grouped by sport type");

app.MapGet("/api/statistics/global", async (IActivityRepository repository) =>
{
    var statistics = await repository.GetGlobalStatisticsAsync();
    return Results.Ok(statistics);
})
.WithName("GetGlobalStatistics")
.WithDescription("Get global statistics including streaks, activity days, year recap, and sport breakdown");

app.MapGet("/api/activities/heatmap", async (
    IActivityRepository repository,
    DateOnly? dateFrom,
    DateOnly? dateTo,
    string? sportTypes,
    bool? includeIndoor) =>
{
    string[]? sportTypesArray = string.IsNullOrWhiteSpace(sportTypes)
        ? null
        : sportTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    var activities = await repository.GetActivitiesForHeatMapAsync(dateFrom, dateTo, sportTypesArray, includeIndoor ?? false);
    return Results.Ok(activities);
})
.WithName("GetHeatMapActivities")
.WithDescription("Get GPS track points for all activities, optionally filtered by date range and sport types, for heat map rendering");

app.MapGet("/api/activities/merge/preview", async (
    Guid activityAId,
    Guid activityBId,
    IActivityMergeService mergeService) =>
{
    try
    {
        var preview = await mergeService.GetMergePreviewAsync(activityAId, activityBId);
        return Results.Ok(preview);
    }
    catch (KeyNotFoundException ex)
    {
        app.Logger.LogWarning(ex, "Activity not found");
        return Results.NotFound("One or both activities not found.");
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Error generating merge preview");
        return Results.Problem("An error occurred while generating the merge preview. Please try again.");
    }
})
.WithName("GetMergePreview")
.WithDescription("Returns a merge preview including suggested mode and detected channels for two activities");

app.MapPost("/api/activities/merge", async (MergeRequest request, IActivityMergeService mergeService) =>
{
    try
    {
        var newId = await mergeService.MergeActivitiesAsync(request);
        return Results.Created($"/api/activities/{newId}", new { id = newId });
    }
    catch (KeyNotFoundException ex)
    {
        app.Logger.LogWarning(ex, "Activity not found");
        return Results.NotFound("One or both activities not found.");
    }
    catch (ArgumentException ex)
    {
        app.Logger.LogWarning(ex, "Invalid merge request");
        return Results.BadRequest("Invalid merge request. Please check your input and try again.");
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Error merging activities");
        return Results.Problem("An error occurred while merging the activities. Please try again.");
    }
})
.WithName("MergeActivities")
.WithDescription("Merge two activities into a new standalone activity using append (concatenate) or merge (overlapping) mode");

app.MapGet("/api/activities/{id}/weather", async (Guid id, IActivityRepository repository, IWeatherService weatherService) =>
{
    var activity = await repository.GetActivityByIdAsync(id);
    if (activity == null) return Results.NotFound();

    if (!string.IsNullOrEmpty(activity.WeatherDataJson))
    {
        var weather = JsonSerializer.Deserialize<WeatherRecord>(activity.WeatherDataJson);
        return Results.Ok(weather);
    }

    // Lazy fetch if missing
    if (!activity.IsIndoor && activity.TrackDataJson != null)
    {
        var trackData = JsonSerializer.Deserialize<List<double?[]>>(activity.TrackDataJson);
        var firstPoint = trackData?.FirstOrDefault(p => p is { Length: > 1 } && p[0].HasValue && p[1].HasValue);
        if (firstPoint != null)
        {
            var ts = firstPoint.Length > 4 ? firstPoint[4] : null;
            var timestamp = ts.HasValue
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)ts.Value).DateTime
                : DateTime.UtcNow;
            var weather = await weatherService.GetWeatherAsync(firstPoint[0]!.Value, firstPoint[1]!.Value, timestamp);
            if (weather != null)
            {
                var weatherJson = JsonSerializer.Serialize(weather);
                await repository.UpdateWeatherDataAsync(activity.Id, weatherJson);
                return Results.Ok(weather);
            }
        }
    }

    return Results.Ok((object?)null);
})
.WithName("GetActivityWeather")
.WithDescription("Get weather data for an activity, with lazy backfill if not yet fetched");

app.MapGet("/api/activities/{id}/best-segments", async (Guid id, IActivityRepository repository) =>
{
    var segments = await repository.GetBestSegmentsByActivityIdAsync(id);
    return Results.Ok(segments);
})
.WithName("GetActivityBestSegments")
.WithDescription("Get best segments (fastest 1/5/10 km) for an activity");

app.MapGet("/api/records", async (string? activityType, IActivityRepository repository) =>
{
    var records = await repository.GetAllRecordsAsync(activityType);
    return Results.Ok(records);
})
.WithName("GetRecords")
.WithDescription("Get personal records, optionally filtered by activity type");

app.MapDefaultEndpoints();

await app.RunAsync();

public record UpdateActivityRequest(string? Title, string? ActivityType, bool? IsIndoor);
public record IntervalsSyncRequest(DateOnly? From, DateOnly? To);
