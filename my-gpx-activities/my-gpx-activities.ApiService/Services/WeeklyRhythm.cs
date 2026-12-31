using my_gpx_activities.ApiService.Models;

namespace my_gpx_activities.ApiService.Services;

public static class WeeklyRhythm
{
    public static DateOnly GetWeekStart(DateOnly date) =>
        date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    public static WeeklySummary Summarize(DateOnly weekStart, IReadOnlyList<WeeklyGoal> goals,
        IReadOnlyList<DailyActivityCount> activities, IReadOnlyList<DailyWellness> wellness)
    {
        var end = weekStart.AddDays(6);
        var days = Enumerable.Range(0, 7).Select(offset =>
        {
            var date = weekStart.AddDays(offset);
            return new WeeklyDay(date, activities.Where(a => a.Date == date).Sum(a => a.Count));
        }).ToList();
        var progress = goals.Select(goal => new WeeklyGoalProgress(goal, activities
            .Where(a => a.Date >= weekStart && a.Date <= end &&
                        goal.ActivityTypes.Contains(a.ActivityType, StringComparer.OrdinalIgnoreCase))
            .Sum(a => a.Count))).ToList();
        var steps = wellness.Where(w => w.Date >= weekStart && w.Date <= end && w.Steps.HasValue)
            .Select(w => (double)w.Steps!.Value).ToList();
        return new WeeklySummary(weekStart, end, days, progress, steps.Count == 0 ? null : steps.Average());
    }
}
