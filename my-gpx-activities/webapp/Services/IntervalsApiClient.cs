using System.Net.Http.Json;

namespace webapp.Services;

public class IntervalsApiClient(IHttpClientFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient("ApiService");
    public record Status(bool Configured, DateTime? LastSyncedAt, int LastCount,
        DateTime? LastAttemptAt, string LastAttemptStatus, string? LastError,
        int ActivitiesImported, int ActivitiesSkipped);
    public record SyncResult(int Fetched, int Upserted, int ActivitiesImported, int ActivitiesSkipped);

    public async Task<Status> GetStatusAsync() =>
        await _client.GetFromJsonAsync<Status>("/api/intervals/status")
        ?? throw new InvalidOperationException("The sync service returned an empty status.");

    public async Task<SyncResult> SyncAsync(DateOnly? from, DateOnly? to)
    {
        using var response = await _client.PostAsJsonAsync("/api/intervals/sync", new { From = from, To = to });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<SyncResult>()
            ?? throw new InvalidOperationException("The sync service returned an empty result.");
    }
}
