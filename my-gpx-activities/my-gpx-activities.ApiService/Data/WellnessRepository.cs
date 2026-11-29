using Dapper;
using my_gpx_activities.ApiService.Models;

namespace my_gpx_activities.ApiService.Data;

public interface IWellnessRepository
{
    Task UpsertManualWeightAsync(DateOnly date, double weightKg);
    Task UpsertAutomatedAsync(DailyWellness wellness);
    Task<IReadOnlyList<DailyWellness>> GetRangeAsync(DateOnly from, DateOnly to);
}

public class WellnessRepository(IDatabaseConnectionFactory connectionFactory) : IWellnessRepository
{
    public async Task UpsertManualWeightAsync(DateOnly date, double weightKg)
    {
        await using var connection = await connectionFactory.CreateConnectionAsync();
        await connection.ExecuteAsync("""
            INSERT INTO daily_wellness (date, weight_kg, weight_source, updated_at)
            VALUES (@Date, @WeightKg, 'Manual', NOW())
            ON CONFLICT (date) DO UPDATE SET
                weight_kg = EXCLUDED.weight_kg, weight_source = 'Manual', updated_at = NOW()
            """, new { Date = date, WeightKg = weightKg });
    }

    public async Task UpsertAutomatedAsync(DailyWellness wellness)
    {
        await using var connection = await connectionFactory.CreateConnectionAsync();
        await connection.ExecuteAsync("""
            INSERT INTO daily_wellness (date, weight_kg, weight_source, sleep_seconds, sleep_score, resting_hr, hrv, steps, updated_at)
            VALUES (@Date, @WeightKg, CASE WHEN @WeightKg IS NULL THEN NULL ELSE @WeightSource END,
                    @SleepSeconds, @SleepScore, @RestingHr, @Hrv, @Steps, NOW())
            ON CONFLICT (date) DO UPDATE SET
                weight_kg = CASE WHEN daily_wellness.weight_source = 'Manual' THEN daily_wellness.weight_kg
                                 ELSE COALESCE(EXCLUDED.weight_kg, daily_wellness.weight_kg) END,
                weight_source = CASE WHEN daily_wellness.weight_source = 'Manual' OR EXCLUDED.weight_kg IS NULL
                                     THEN daily_wellness.weight_source ELSE EXCLUDED.weight_source END,
                sleep_seconds = COALESCE(EXCLUDED.sleep_seconds, daily_wellness.sleep_seconds),
                sleep_score = COALESCE(EXCLUDED.sleep_score, daily_wellness.sleep_score),
                resting_hr = COALESCE(EXCLUDED.resting_hr, daily_wellness.resting_hr),
                hrv = COALESCE(EXCLUDED.hrv, daily_wellness.hrv),
                steps = COALESCE(EXCLUDED.steps, daily_wellness.steps),
                updated_at = NOW()
            """, wellness);
    }

    public async Task<IReadOnlyList<DailyWellness>> GetRangeAsync(DateOnly from, DateOnly to)
    {
        await using var connection = await connectionFactory.CreateConnectionAsync();
        var rows = await connection.QueryAsync<DailyWellness>("""
            SELECT date AS "Date", weight_kg AS "WeightKg", weight_source AS "WeightSource",
                   sleep_seconds AS "SleepSeconds", sleep_score AS "SleepScore", resting_hr AS "RestingHr",
                   hrv AS "Hrv", steps AS "Steps", updated_at AS "UpdatedAt"
            FROM daily_wellness WHERE date >= @From AND date <= @To ORDER BY date
            """, new { From = from, To = to });
        return rows.ToList();
    }
}
