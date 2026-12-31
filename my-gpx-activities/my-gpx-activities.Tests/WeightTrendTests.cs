using my_gpx_activities.ApiService.Models;
using my_gpx_activities.ApiService.Services;

namespace my_gpx_activities.Tests;

[TestFixture]
[Category("Unit")]
public class WeightTrendTests
{
    [Test]
    public void Calculate_EmptyAndSingleWeight_HasNoWeeklyRate()
    {
        var day = new DateOnly(2026, 1, 1);
        Assert.That(WeightTrend.Calculate([], day, day).WeeklyRateOfChangeKg, Is.Null);
        var result = WeightTrend.Calculate([new DailyWellness { Date = day, WeightKg = 80 }], day, day);
        Assert.That(result.WeeklyRateOfChangeKg, Is.Null);
        Assert.That(result.Entries.Single().MovingAverage7dKg, Is.EqualTo(80));
    }
}
