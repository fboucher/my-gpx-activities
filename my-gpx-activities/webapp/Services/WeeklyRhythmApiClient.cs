using System.Net.Http.Json;

namespace webapp.Services;

public class WeeklyRhythmApiClient(IHttpClientFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient("ApiService");
    public record Goal(Guid Id, string Name, int TargetSessions, string[] ActivityTypes, int SortOrder);
    public record GoalRequest(string Name, int TargetSessions, string[] ActivityTypes, int SortOrder);
    public record Day(DateOnly Date, int ActivityCount);
    public record Progress(Goal Goal, int CompletedSessions);
    public record Summary(DateOnly WeekStart, DateOnly WeekEnd, List<Day> Days, List<Progress> Goals, double? AverageSteps);

    public async Task<Summary> GetSummaryAsync(int utcOffsetMinutes = 0) =>
        await _client.GetFromJsonAsync<Summary>($"/api/weekly-summary?utcOffsetMinutes={utcOffsetMinutes}")
        ?? throw new InvalidOperationException("The weekly summary was empty.");

    public async Task<List<Goal>> GetGoalsAsync() =>
        await _client.GetFromJsonAsync<List<Goal>>("/api/weekly-goals")
        ?? throw new InvalidOperationException("The weekly goals response was empty.");

    public async Task SaveAsync(Guid? id, GoalRequest request)
    {
        using var response = id.HasValue
            ? await _client.PutAsJsonAsync($"/api/weekly-goals/{id}", request)
            : await _client.PostAsJsonAsync("/api/weekly-goals", request);
        response.EnsureSuccessStatusCode();
    }

    public async Task DeleteAsync(Guid id)
    {
        using var response = await _client.DeleteAsync($"/api/weekly-goals/{id}");
        response.EnsureSuccessStatusCode();
    }
}
