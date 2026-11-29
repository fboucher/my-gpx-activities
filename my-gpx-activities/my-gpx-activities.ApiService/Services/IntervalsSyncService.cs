using Microsoft.Extensions.Options;
using my_gpx_activities.ApiService.Data;

namespace my_gpx_activities.ApiService.Services;

public record IntervalsSyncStatus(bool Configured, DateTime? LastSyncedAt, int LastCount);
public record IntervalsSyncResult(int Fetched, int Upserted, int ActivitiesImported, int ActivitiesSkipped);

public class IntervalsSyncService(IServiceScopeFactory scopeFactory, IOptions<IntervalsIcuOptions> options)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime? _lastSyncedAt;
    private int _lastCount;

    public bool Configured => !string.IsNullOrWhiteSpace(options.Value.AthleteId) && !string.IsNullOrWhiteSpace(options.Value.ApiKey);
    public IntervalsSyncStatus GetStatus() => new(Configured, _lastSyncedAt, _lastCount);

    public async Task<IntervalsSyncResult> SyncAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (!Configured) throw new InvalidOperationException("Intervals.icu credentials are not configured.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var scope = scopeFactory.CreateScope();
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
            _lastCount = entries.Count;
            _lastSyncedAt = DateTime.UtcNow;
            return new IntervalsSyncResult(entries.Count, entries.Count, activities.Imported, activities.Skipped);
        }
        finally
        {
            _gate.Release();
        }
    }
}
