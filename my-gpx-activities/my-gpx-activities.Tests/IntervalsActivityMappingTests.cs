using my_gpx_activities.ApiService.Services;

namespace my_gpx_activities.Tests;

[TestFixture]
[Category("Unit")]
public class IntervalsActivityMappingTests
{
    [TestCase("VirtualRide", "Indoor Cycling", true)]
    [TestCase("WeightTraining", "Strength", true)]
    [TestCase("Workout", "Strength", true)]
    [TestCase("Ride", "Cycle", false)]
    [TestCase("Walk", "Walk", false)]
    [TestCase("Hike", "Hike", false)]
    [TestCase("NordicSki", "Nordic Ski", false)]
    [TestCase("Kayaking", "Kayak", false)]
    public void MapType_UsesLocalSportAndIndoorFlag(string input, string expected, bool indoor)
    {
        Assert.That(IntervalsActivitySync.MapType(input), Is.EqualTo((expected, indoor)));
    }
}
