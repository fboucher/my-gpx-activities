using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using System.IO.Compression;
using System.Net;
using Microsoft.Extensions.Options;
using my_gpx_activities.ApiService.Models;

namespace my_gpx_activities.ApiService.Services;

public class IntervalsIcuClient(HttpClient client, IOptions<IntervalsIcuOptions> options)
{
    public async Task<IReadOnlyList<DailyWellness>> GetWellnessAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var request = CreateRequest($"athlete/{Uri.EscapeDataString(settings.AthleteId!)}/wellness?oldest={from:yyyy-MM-dd}&newest={to:yyyy-MM-dd}");
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var entries = await response.Content.ReadFromJsonAsync<List<WellnessPayload>>(cancellationToken)
            ?? throw new InvalidDataException("Intervals.icu returned an empty wellness response.");
        return entries.Select(item => new DailyWellness
        {
            Date = item.Id,
            WeightKg = item.Weight,
            WeightSource = item.Weight.HasValue ? "IntervalsIcu" : null,
            SleepSeconds = item.SleepSecs,
            SleepScore = item.SleepScore,
            RestingHr = item.RestingHr,
            Hrv = item.Hrv,
            Steps = item.Steps
        }).ToList();
    }

    public async Task<IReadOnlyList<IntervalsActivity>> GetActivitiesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        using var request = CreateRequest($"athlete/{Uri.EscapeDataString(options.Value.AthleteId!)}/activities?oldest={from:yyyy-MM-dd}&newest={to:yyyy-MM-dd}");
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<IntervalsActivity>>(cancellationToken)
            ?? throw new InvalidDataException("Intervals.icu returned an empty activity response.");
    }

    public async Task<byte[]?> GetOriginalFitAsync(IntervalsActivity activity, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(activity.FileType) &&
            !activity.FileType.Equals("fit", StringComparison.OrdinalIgnoreCase))
            return null;
        using var request = CreateRequest($"activity/{Uri.EscapeDataString(activity.Id!)}/file");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return null;
        response.EnsureSuccessStatusCode();
        const int maxBytes = 10 * 1024 * 1024;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var bytes = await ReadLimitedAsync(stream, maxBytes, cancellationToken);
        if (bytes.Length >= 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
        {
            using var compressed = new MemoryStream(bytes);
            await using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
            bytes = await ReadLimitedAsync(gzip, maxBytes, cancellationToken);
        }
        if (bytes.Length >= 12 && bytes[8] == '.' && bytes[9] == 'F' && bytes[10] == 'I' && bytes[11] == 'T')
            return bytes;
        if (activity.FileType?.Equals("fit", StringComparison.OrdinalIgnoreCase) == true)
            throw new InvalidDataException("Intervals.icu returned an invalid original FIT file.");
        return null;
    }

    private HttpRequestMessage CreateRequest(string uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"API_KEY:{options.Value.ApiKey}")));
        return request;
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream stream, int maximumBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maximumBytes)
                throw new InvalidDataException("The Intervals.icu activity file exceeds the 10 MB limit.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
        return buffer.ToArray();
    }

    private sealed class WellnessPayload
    {
        [JsonPropertyName("id")] public DateOnly Id { get; set; }
        [JsonPropertyName("weight")] public double? Weight { get; set; }
        [JsonPropertyName("sleepSecs")] public int? SleepSecs { get; set; }
        [JsonPropertyName("sleepScore")] public double? SleepScore { get; set; }
        [JsonPropertyName("restingHR")] public double? RestingHr { get; set; }
        [JsonPropertyName("hrv")] public double? Hrv { get; set; }
        [JsonPropertyName("steps")] public int? Steps { get; set; }
    }
}
