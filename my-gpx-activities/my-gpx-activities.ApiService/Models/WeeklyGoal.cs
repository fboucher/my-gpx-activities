namespace my_gpx_activities.ApiService.Models;

public class WeeklyGoal
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int TargetSessions { get; set; }
    public string[] ActivityTypes { get; set; } = [];
    public int SortOrder { get; set; }
}

public record WeeklyGoalRequest(string? Name, int TargetSessions, string[]? ActivityTypes, int SortOrder);
public record DailyActivityCount(DateOnly Date, string ActivityType, int Count);
public record WeeklyDay(DateOnly Date, int ActivityCount);
public record WeeklyGoalProgress(WeeklyGoal Goal, int CompletedSessions);
public record WeeklySummary(DateOnly WeekStart, DateOnly WeekEnd, IReadOnlyList<WeeklyDay> Days,
    IReadOnlyList<WeeklyGoalProgress> Goals, double? AverageSteps);
