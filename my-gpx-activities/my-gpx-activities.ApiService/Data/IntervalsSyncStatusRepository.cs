using Dapper;

namespace my_gpx_activities.ApiService.Data;

public class StoredIntervalsSyncStatus
{
    public DateTime? LastSyncedAt { get; set; }
    public DateTime? LastAttemptAt { get; set; }
    public string LastAttemptStatus { get; set; } = "Never";
    public string? LastError { get; set; }
    public int LastCount { get; set; }
    public int ActivitiesImported { get; set; }
    public int ActivitiesSkipped { get; set; }
}

public class IntervalsSyncStatusRepository(IDatabaseConnectionFactory factory)
{
    public async Task<StoredIntervalsSyncStatus> GetAsync()
    {
        await using var connection = await factory.CreateConnectionAsync();
        return await connection.QuerySingleAsync<StoredIntervalsSyncStatus>("""
            SELECT last_success_at AS "LastSyncedAt", last_attempt_at AS "LastAttemptAt",
                   last_attempt_status AS "LastAttemptStatus", last_error AS "LastError",
                   last_wellness_count AS "LastCount", last_activities_imported AS "ActivitiesImported",
                   last_activities_skipped AS "ActivitiesSkipped"
            FROM intervals_sync_status WHERE id = 1
            """);
    }

    public async Task MarkRunningAsync()
    {
        await using var connection = await factory.CreateConnectionAsync();
        await connection.ExecuteAsync("""
            UPDATE intervals_sync_status SET last_attempt_at = NOW(), last_attempt_status = 'Running', last_error = NULL WHERE id = 1
            """);
    }

    public async Task MarkSuccessAsync(int wellnessCount, int imported, int skipped)
    {
        await using var connection = await factory.CreateConnectionAsync();
        await connection.ExecuteAsync("""
            UPDATE intervals_sync_status SET last_success_at = NOW(), last_attempt_status = 'Succeeded',
                last_error = NULL, last_wellness_count = @WellnessCount,
                last_activities_imported = @Imported, last_activities_skipped = @Skipped WHERE id = 1
            """, new { WellnessCount = wellnessCount, Imported = imported, Skipped = skipped });
    }

    public async Task MarkFailedAsync(string error)
    {
        await using var connection = await factory.CreateConnectionAsync();
        await connection.ExecuteAsync("""
            UPDATE intervals_sync_status SET last_attempt_status = 'Failed', last_error = @Error WHERE id = 1
            """, new { Error = error });
    }
}
