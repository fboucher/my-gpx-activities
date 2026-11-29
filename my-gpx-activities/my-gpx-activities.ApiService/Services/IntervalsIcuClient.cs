using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using my_gpx_activities.ApiService.Models;

namespace my_gpx_activities.ApiService.Services;

public class IntervalsIcuClient(HttpClient client, IOptions<IntervalsIcuOptions> options)
{
    public async Task<IReadOnlyList<DailyWellness>> GetWellnessAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"athlete/{Uri.EscapeDataString(settings.AthleteId!)}/wellness?oldest={from:yyyy-MM-dd}&newest={to:yyyy-MM-dd}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"API_KEY:{settings.ApiKey}")));
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var entries = await response.Content.ReadFromJsonAsync<List<WellnessPayload>>(cancellationToken)
            ?? throw new InvalidDataException("Intervals.icu returned an empty wellness response.");
        return entries.Select(item => new DailyWellness
        {
            Date = item.Id,
            WeightKg = item.Weight,
            WeightSource = item.Weight.HasValue ? "IntervalsIcu" : null,
            SleepSeconds = item.SleepSecs,
            SleepScore = item.SleepScore,
            RestingHr = item.RestingHr,
            Hrv = item.Hrv,
            Steps = item.Steps
        }).ToList();
    }

    private sealed class WellnessPayload
    {
        [JsonPropertyName("id")] public DateOnly Id { get; set; }
        [JsonPropertyName("weight")] public double? Weight { get; set; }
        [JsonPropertyName("sleepSecs")] public int? SleepSecs { get; set; }
        [JsonPropertyName("sleepScore")] public double? SleepScore { get; set; }
        [JsonPropertyName("restingHR")] public double? RestingHr { get; set; }
        [JsonPropertyName("hrv")] public double? Hrv { get; set; }
        [JsonPropertyName("steps")] public int? Steps { get; set; }
    }
}
