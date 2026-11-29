using System.Net.Http.Json;

namespace webapp.Services;

public class WellnessApiClient(IHttpClientFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient("ApiService");

    public record WellnessRecord(DateOnly Date, double? WeightKg, string? WeightSource, int? SleepSeconds,
        double? SleepScore, double? RestingHr, double? Hrv, int? Steps, DateTime UpdatedAt);
    public record TrendPoint(WellnessRecord Wellness, double? MovingAverage7dKg);
    public record Trend(List<TrendPoint> Entries, double? WeeklyRateOfChangeKg);

    public async Task<Trend> GetTrendAsync(DateOnly from, DateOnly to)
        => await _client.GetFromJsonAsync<Trend>($"/api/wellness?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}")
            ?? throw new InvalidOperationException("The wellness service returned an empty response.");

    public async Task LogWeightAsync(DateOnly date, double weightKg)
    {
        using var response = await _client.PutAsJsonAsync($"/api/wellness/{date:yyyy-MM-dd}/weight", new { WeightKg = weightKg });
        response.EnsureSuccessStatusCode();
    }
}
