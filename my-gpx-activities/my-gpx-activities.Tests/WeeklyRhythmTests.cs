using my_gpx_activities.ApiService.Models;
using my_gpx_activities.ApiService.Services;

namespace my_gpx_activities.Tests;

[TestFixture]
[Category("Unit")]
public class WeeklyRhythmTests
{
    [TestCase(2026, 1, 5, 2026, 1, 5)]
    [TestCase(2026, 1, 11, 2026, 1, 5)]
    [TestCase(2026, 1, 1, 2025, 12, 29)]
    public void GetWeekStart_ReturnsMonday(int year, int month, int day, int expectedYear, int expectedMonth, int expectedDay)
    {
        Assert.That(WeeklyRhythm.GetWeekStart(new DateOnly(year, month, day)),
            Is.EqualTo(new DateOnly(expectedYear, expectedMonth, expectedDay)));
    }

    [Test]
    public void Summarize_CountsMappedTypesAndOnlyRecordedSteps()
    {
        var monday = new DateOnly(2026, 1, 5);
        WeeklyGoal[] goals = [new() { Name = "Cycling", TargetSessions = 3, ActivityTypes = ["Cycle", "Indoor Cycling"] }];
        DailyActivityCount[] activities =
        [
            new(monday, "cycle", 1), new(monday.AddDays(6), "Indoor Cycling", 2),
            new(monday.AddDays(7), "Cycle", 5), new(monday, "Walk", 1)
        ];
        DailyWellness[] wellness = [new() { Date = monday, Steps = 2000 }, new() { Date = monday.AddDays(6), Steps = 4000 }];
        var result = WeeklyRhythm.Summarize(monday, goals, activities, wellness);
        Assert.Multiple(() =>
        {
            Assert.That(result.Goals.Single().CompletedSessions, Is.EqualTo(3));
            Assert.That(result.Days[0].ActivityCount, Is.EqualTo(2));
            Assert.That(result.Days[6].ActivityCount, Is.EqualTo(2));
            Assert.That(result.AverageSteps, Is.EqualTo(3000));
        });
    }
}
