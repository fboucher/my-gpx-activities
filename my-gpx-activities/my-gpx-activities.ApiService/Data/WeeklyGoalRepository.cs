using Dapper;
using my_gpx_activities.ApiService.Models;

namespace my_gpx_activities.ApiService.Data;

public class WeeklyGoalRepository(IDatabaseConnectionFactory factory)
{
    public async Task<IReadOnlyList<WeeklyGoal>> GetGoalsAsync()
    {
        await using var connection = await factory.CreateConnectionAsync();
        var goals = await connection.QueryAsync<WeeklyGoal>("""
            SELECT id AS "Id", name AS "Name", target_sessions AS "TargetSessions",
                   activity_types AS "ActivityTypes", sort_order AS "SortOrder"
            FROM weekly_goals ORDER BY sort_order, name, id
            """);
        return goals.ToList();
    }

    public async Task CreateAsync(WeeklyGoal goal)
    {
        await using var connection = await factory.CreateConnectionAsync();
        await connection.ExecuteAsync("""
            INSERT INTO weekly_goals (id, name, target_sessions, activity_types, sort_order)
            VALUES (@Id, @Name, @TargetSessions, @ActivityTypes, @SortOrder)
            """, goal);
    }

    public async Task<bool> UpdateAsync(WeeklyGoal goal)
    {
        await using var connection = await factory.CreateConnectionAsync();
        return await connection.ExecuteAsync("""
            UPDATE weekly_goals SET name = @Name, target_sessions = @TargetSessions,
                activity_types = @ActivityTypes, sort_order = @SortOrder WHERE id = @Id
            """, goal) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        await using var connection = await factory.CreateConnectionAsync();
        return await connection.ExecuteAsync("DELETE FROM weekly_goals WHERE id = @Id", new { Id = id }) > 0;
    }

    public async Task<IReadOnlyList<DailyActivityCount>> GetActivityCountsAsync(DateOnly from, DateOnly to, int utcOffsetMinutes = 0)
    {
        await using var connection = await factory.CreateConnectionAsync();
        var counts = await connection.QueryAsync<DailyActivityCount>("""
            SELECT ((start_date_time AT TIME ZONE 'UTC') + make_interval(mins => @Offset))::date AS "Date",
                   activity_type AS "ActivityType", COUNT(*)::int AS "Count"
            FROM activities
            WHERE start_date_time >= @From AND start_date_time < @End
            GROUP BY ((start_date_time AT TIME ZONE 'UTC') + make_interval(mins => @Offset))::date, activity_type
            """, new
        {
            From = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(-utcOffsetMinutes),
            End = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(-utcOffsetMinutes),
            Offset = utcOffsetMinutes
        });
        return counts.ToList();
    }
}
