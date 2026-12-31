namespace my_gpx_activities.ApiService.Models;

public record ManualActivityRequest(
    string? ActivityType,
    DateTimeOffset? StartDateTime,
    int DurationSeconds,
    bool IsIndoor,
    string? Title);
