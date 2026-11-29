using Microsoft.Extensions.Options;
using my_gpx_activities.ApiService.Data;

namespace my_gpx_activities.ApiService.Services;

public record IntervalsSyncStatus(bool Configured, DateTime? LastSyncedAt, int LastCount,
    DateTime? LastAttemptAt, string LastAttemptStatus, string? LastError, int ActivitiesImported, int ActivitiesSkipped);
public record IntervalsSyncResult(int Fetched, int Upserted, int ActivitiesImported, int ActivitiesSkipped);

public class IntervalsSyncService(IServiceScopeFactory scopeFactory, IOptions<IntervalsIcuOptions> options,
    ILogger<IntervalsSyncService> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool Configured => !string.IsNullOrWhiteSpace(options.Value.AthleteId) && !string.IsNullOrWhiteSpace(options.Value.ApiKey);
    public async Task<IntervalsSyncStatus> GetStatusAsync()
    {
        using var scope = scopeFactory.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IntervalsSyncStatusRepository>().GetAsync();
        return new(Configured, stored.LastSyncedAt, stored.LastCount, stored.LastAttemptAt, stored.LastAttemptStatus,
            stored.LastError, stored.ActivitiesImported, stored.ActivitiesSkipped);
    }

    public async Task<IntervalsSyncResult> SyncAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (!Configured) throw new InvalidOperationException("Intervals.icu credentials are not configured.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var status = scope.ServiceProvider.GetRequiredService<IntervalsSyncStatusRepository>();
            await status.MarkRunningAsync();
            try
            {
                var client = scope.ServiceProvider.GetRequiredService<IntervalsIcuClient>();
                var repository = scope.ServiceProvider.GetRequiredService<IWellnessRepository>();
                var entries = await client.GetWellnessAsync(from, to, cancellationToken);
                foreach (var entry in entries)
                {
                    if (entry.Date < from || entry.Date > to)
                        throw new InvalidDataException("Intervals.icu returned a wellness entry outside the requested range.");
                    await repository.UpsertAutomatedAsync(entry);
                }
                var activities = await scope.ServiceProvider.GetRequiredService<IntervalsActivitySync>()
                    .SyncAsync(from, to, cancellationToken);
                await status.MarkSuccessAsync(entries.Count, activities.Imported, activities.Skipped);
                return new IntervalsSyncResult(entries.Count, entries.Count, activities.Imported, activities.Skipped);
            }
            catch (Exception ex)
            {
                var message = ex switch
                {
                    HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
                        => "Intervals.icu authentication failed. Check credentials.",
                    OperationCanceledException when cancellationToken.IsCancellationRequested => "Sync was interrupted.",
                    OperationCanceledException => "Intervals.icu sync timed out.",
                    HttpRequestException => "Intervals.icu could not be reached.",
                    InvalidDataException or System.Text.Json.JsonException => "Intervals.icu returned invalid data.",
                    _ => "Sync failed. Check application logs."
                };
                try { await status.MarkFailedAsync(message); }
                catch (Exception statusError) { logger.LogError(statusError, "Could not persist Intervals.icu sync failure status"); }
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
