using Microsoft.Extensions.Options;

namespace my_gpx_activities.ApiService.Services;

public class IntervalsBackgroundSync(IntervalsSyncService sync, IOptions<IntervalsIcuOptions> options,
    ILogger<IntervalsBackgroundSync> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!sync.Configured)
        {
            logger.LogInformation("Scheduled Intervals.icu sync is disabled because credentials are not configured.");
            return;
        }
        var hours = options.Value.SyncIntervalHours;
        if (!double.IsFinite(hours) || hours < 1.0 / 3600000 || hours > 720)
            throw new InvalidOperationException("IntervalsIcu:SyncIntervalHours must be between one millisecond and 720 hours.");
        var interval = TimeSpan.FromHours(hours);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var status = await sync.GetStatusAsync();
                var today = DateOnly.FromDateTime(DateTime.UtcNow);
                var last = status.LastSyncedAt.HasValue ? DateOnly.FromDateTime(status.LastSyncedAt.Value) : today;
                var lookback = status.LastSyncedAt.HasValue ? 7 : 29;
                var from = DateOnly.FromDayNumber(Math.Max(0, Math.Min(last.DayNumber, today.DayNumber) - lookback));
                await sync.SyncAsync(from, today, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "Scheduled Intervals.icu sync failed"); }
            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
