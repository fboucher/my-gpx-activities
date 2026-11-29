namespace my_gpx_activities.ApiService.Services;

public class IntervalsIcuOptions
{
    public string? AthleteId { get; set; }
    public string? ApiKey { get; set; }
    public double SyncIntervalHours { get; set; } = 6;
}
