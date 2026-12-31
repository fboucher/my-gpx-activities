using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using my_gpx_activities.ApiService.Services;

namespace my_gpx_activities.Tests;

[TestFixture]
[Category("Unit")]
public class IntervalsIcuClientTests
{
    [Test]
    public async Task GetWellness_MapsFieldsAndAuthenticates()
    {
        var handler = new StubHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://intervals.icu/api/v1/") };
        var client = new IntervalsIcuClient(http, Options.Create(new IntervalsIcuOptions { AthleteId = "i1", ApiKey = "test-key" }));
        var result = await client.GetWellnessAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2), CancellationToken.None);
        var item = result.Single();
        Assert.Multiple(() =>
        {
            Assert.That(handler.Path, Does.Contain("athlete/i1/wellness?oldest=2026-01-01&newest=2026-01-02"));
            Assert.That(handler.Authorization, Is.EqualTo("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("API_KEY:test-key"))));
            Assert.That(item.Date, Is.EqualTo(new DateOnly(2026, 1, 1)));
            Assert.That(item.WeightKg, Is.EqualTo(80.5));
            Assert.That(item.WeightSource, Is.EqualTo("IntervalsIcu"));
            Assert.That(item.SleepSeconds, Is.EqualTo(20000));
            Assert.That(item.SleepScore, Is.EqualTo(75));
            Assert.That(item.RestingHr, Is.EqualTo(55));
            Assert.That(item.Hrv, Is.EqualTo(45));
            Assert.That(item.Steps, Is.EqualTo(1234));
        });
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public string? Path { get; private set; }
        public string? Authorization { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri!.PathAndQuery;
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""[{"id":"2026-01-01","weight":80.5,"sleepSecs":20000,"sleepScore":75,"restingHR":55,"hrv":45,"steps":1234}]""", Encoding.UTF8, "application/json")
            });
        }
    }
}
