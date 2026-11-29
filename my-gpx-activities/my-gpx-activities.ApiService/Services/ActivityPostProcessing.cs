using System.Text.Json;
using my_gpx_activities.ApiService.Data;

namespace my_gpx_activities.ApiService.Services;

public static class ActivityPostProcessing
{
    public static async Task ProcessAsync(Guid activityId, string activityType, List<double?[]> pointsData,
        IWeatherService weatherService, IBestSegmentService bestSegmentService, IActivityRepository activityRepository,
        ILogger logger)
    {
        try
        {
            var firstPoint = pointsData.FirstOrDefault(p => p.Length > 1 && p[0].HasValue && p[1].HasValue);
            var storedActivity = await activityRepository.GetActivityByIdAsync(activityId)
                ?? throw new InvalidOperationException($"Activity {activityId} no longer exists.");
            if (firstPoint != null && !storedActivity.IsIndoor)
            {
                var ts = firstPoint.Length > 4 ? firstPoint[4] : null;
                var timestamp = ts.HasValue
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)ts.Value).DateTime
                    : DateTime.UtcNow;
                var weather = await weatherService.GetWeatherAsync(firstPoint[0]!.Value, firstPoint[1]!.Value, timestamp);
                if (weather != null)
                    await activityRepository.UpdateWeatherDataAsync(activityId, JsonSerializer.Serialize(weather));
            }
            var segments = bestSegmentService.ComputeBestSegments(pointsData);
            if (segments.Count > 0)
            {
                foreach (var segment in segments) segment.ActivityId = activityId;
                await activityRepository.SaveBestSegmentsAsync(segments);
            }
            await activityRepository.RecalculateRecordsAsync(activityType);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Post-import processing (weather/segments/records) failed for activity {ActivityId}", activityId);
        }
    }
}
