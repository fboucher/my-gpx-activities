namespace my_gpx_activities.ApiService.Models;

public class DailyWellness
{
    public DateOnly Date { get; set; }
    public double? WeightKg { get; set; }
    public string? WeightSource { get; set; }
    public int? SleepSeconds { get; set; }
    public double? SleepScore { get; set; }
    public double? RestingHr { get; set; }
    public double? Hrv { get; set; }
    public int? Steps { get; set; }
    public DateTime UpdatedAt { get; set; }
}
