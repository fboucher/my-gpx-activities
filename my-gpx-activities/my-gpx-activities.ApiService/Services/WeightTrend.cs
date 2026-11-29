using my_gpx_activities.ApiService.Models;

namespace my_gpx_activities.ApiService.Services;

public record WellnessTrendPoint(DailyWellness Wellness, double? MovingAverage7dKg);
public record WellnessTrend(IReadOnlyList<WellnessTrendPoint> Entries, double? WeeklyRateOfChangeKg);

public static class WeightTrend
{
    public static WellnessTrend Calculate(IReadOnlyList<DailyWellness> records, DateOnly from, DateOnly to)
    {
        var ordered = records.OrderBy(x => x.Date).ToList();
        var entries = ordered.Where(x => x.Date >= from && x.Date <= to)
            .Select(x => new WellnessTrendPoint(x, x.WeightKg.HasValue
                ? ordered.Where(w => w.WeightKg.HasValue && w.Date.DayNumber >= x.Date.DayNumber - 6 && w.Date <= x.Date)
                    .Average(w => w.WeightKg!.Value)
                : null)).ToList();
        var weights = entries.Where(x => x.Wellness.WeightKg.HasValue).ToList();
        double? rate = weights.Count < 2 || weights[^1].Wellness.Date == weights[0].Wellness.Date ? null :
            (weights[^1].Wellness.WeightKg!.Value - weights[0].Wellness.WeightKg!.Value) * 7 /
            (weights[^1].Wellness.Date.DayNumber - weights[0].Wellness.Date.DayNumber);
        return new WellnessTrend(entries, rate);
    }
}
