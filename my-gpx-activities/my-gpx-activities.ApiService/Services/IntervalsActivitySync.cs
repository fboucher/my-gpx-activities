using System.Globalization;
using System.Text.Json;
using my_gpx_activities.ApiService.Data;
using my_gpx_activities.ApiService.Models;

namespace my_gpx_activities.ApiService.Services;

public record ActivitySyncCounts(int Imported, int Skipped);

public class IntervalsActivitySync(
    IntervalsIcuClient client,
    IActivityRepository repository,
    IActivityTypeRepository typeRepository,
    IFitParserService fitParser,
    IActivityMetricsService metricsService,
    IBestSegmentService bestSegmentService,
    IWeatherService weatherService,
    ILogger<IntervalsActivitySync> logger)
{
    public async Task<ActivitySyncCounts> SyncAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var activities = await client.GetActivitiesAsync(from, to, cancellationToken);
        var imported = 0;
        var skipped = 0;
        foreach (var item in activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(item.Id) || item.ElapsedTime is null or <= 0 ||
                !DateTimeOffset.TryParse(item.StartDate, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start) ||
                start.UtcDateTime > DateTime.MaxValue.AddSeconds(-item.ElapsedTime.Value))
                throw new InvalidDataException("Intervals.icu returned an activity with an invalid ID, UTC start time, or duration.");
            var externalId = $"intervals:{item.Id}";
            if (await repository.IsDuplicateAsync(externalId, start.UtcDateTime, item.ElapsedTime.Value))
            {
                skipped++;
                continue;
            }

            var (type, indoor) = MapType(item.Type);
            var existingType = await typeRepository.GetActivityTypeByNameAsync(type);
            if (existingType == null)
                await typeRepository.CreateActivityTypeAsync(new ActivityType { Name = type, Icon = "directions_run", Color = "#888888" });
            else
                type = existingType.Name;

            var file = await client.GetOriginalFitAsync(item, cancellationToken);
            var points = file == null ? [] : await fitParser.ParseFitAsync(new MemoryStream(file));
            var gps = points.Where(p => p.Latitude.HasValue && p.Longitude.HasValue).ToList();
            var metrics = gps.Count >= 2
                ? metricsService.CalculateMetrics(gps.Select(p => p.Latitude!.Value).ToList(),
                    gps.Select(p => p.Longitude!.Value).ToList(), gps.Select(p => p.Elevation).ToList(),
                    gps.Select(p => p.Timestamp).ToList())
                : new ActivityMetricsResult
                {
                    DistanceMeters = item.Distance ?? 0,
                    ElevationGainMeters = item.ElevationGain ?? 0,
                    AverageSpeedMs = item.AverageSpeed ?? 0,
                    MaxSpeedMs = item.MaxSpeed ?? 0
                };
            var coordinates = gps.Select(p => new[] { p.Latitude!.Value, p.Longitude!.Value }).ToList();
            var trackData = points.Select(p => new double?[]
            {
                p.Latitude, p.Longitude, p.Elevation, p.HeartRate,
                new DateTimeOffset(p.Timestamp).ToUnixTimeMilliseconds(), p.Cadence
            }).ToList();
            var title = string.IsNullOrWhiteSpace(item.Name) ? $"{type} {start:yyyy-MM-dd}" : item.Name.Trim();
            if (title.Length > 200) title = title[..200];
            var activity = new Activity
            {
                Title = title, ActivityType = type, Source = "IntervalsIcu", ExternalId = externalId,
                IsIndoor = indoor, StartDateTime = start.UtcDateTime, EndDateTime = start.UtcDateTime.AddSeconds(item.ElapsedTime.Value),
                DistanceMeters = metrics.DistanceMeters, ElevationGainMeters = metrics.ElevationGainMeters,
                ElevationLossMeters = metrics.ElevationLossMeters, AverageSpeedMs = metrics.AverageSpeedMs,
                MaxSpeedMs = metrics.MaxSpeedMs, TrackPointCount = points.Count,
                TrackCoordinatesJson = coordinates.Count == 0 ? null : JsonSerializer.Serialize(coordinates),
                TrackDataJson = trackData.Count == 0 ? null : JsonSerializer.Serialize(trackData)
            };
            try
            {
                await repository.CreateActivityAsync(activity);
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation &&
                                                     ex.ConstraintName == "idx_activities_external_id")
            {
                skipped++;
                continue;
            }
            await ActivityPostProcessing.ProcessAsync(activity.Id, type, trackData, weatherService, bestSegmentService, repository, logger);
            imported++;
        }
        return new ActivitySyncCounts(imported, skipped);
    }

    public static (string Type, bool IsIndoor) MapType(string? type) => type?.Trim().ToUpperInvariant() switch
    {
        "VIRTUALRIDE" => ("Indoor Cycling", true),
        "VIRTUALRUN" => ("Run", true),
        "WEIGHTTRAINING" or "WORKOUT" => ("Strength", true),
        "RIDE" or "MOUNTAINBIKERIDE" or "GRAVELRIDE" => ("Cycle", false),
        "RUN" or "TRAILRUN" => ("Run", false),
        "WALK" => ("Walk", false),
        "HIKE" => ("Hike", false),
        "NORDICSKI" => ("Nordic Ski", false),
        "KAYAKING" => ("Kayak", false),
        "SWIM" => ("Swim", false),
        _ => (string.IsNullOrWhiteSpace(type) ? "Unknown" : type.Trim()[..Math.Min(type.Trim().Length, 50)], false)
    };
}
