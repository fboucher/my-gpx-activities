using System.Text.Json.Serialization;

namespace my_gpx_activities.ApiService.Models;

public class IntervalsActivity
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("start_date")] public string? StartDate { get; set; }
    [JsonPropertyName("elapsed_time")] public int? ElapsedTime { get; set; }
    [JsonPropertyName("file_type")] public string? FileType { get; set; }
    [JsonPropertyName("distance")] public double? Distance { get; set; }
    [JsonPropertyName("total_elevation_gain")] public double? ElevationGain { get; set; }
    [JsonPropertyName("average_speed")] public double? AverageSpeed { get; set; }
    [JsonPropertyName("max_speed")] public double? MaxSpeed { get; set; }
}
