using my_gpx_activities.ApiService.Services;

namespace my_gpx_activities.Tests;

[TestFixture]
[Category("Unit")]
public class FitImportTests
{
    private FitParserService _service = null!;

    [SetUp]
    public void SetUp() => _service = new FitParserService();

    private static byte[] BuildFitWithGps(
        double lat,
        double lon,
        double ele,
        DateTime time,
        bool bigEndian = false,
        byte? sessionSport = null,
        byte? sessionSubSport = null,
        byte? sportMsgSport = null,
        byte? sportMsgSubSport = null,
        bool useInvalidGpsSentinel = false,
        double? enhancedEle = null)
    {
        var records = new List<byte>();

        void WriteUInt16(ushort value)
        {
            if (bigEndian)
            {
                records.Add((byte)((value >> 8) & 0xFF));
                records.Add((byte)(value & 0xFF));
            }
            else
            {
                records.Add((byte)(value & 0xFF));
                records.Add((byte)((value >> 8) & 0xFF));
            }
        }

        void WriteUInt32(uint value)
        {
            if (bigEndian)
            {
                records.Add((byte)((value >> 24) & 0xFF));
                records.Add((byte)((value >> 16) & 0xFF));
                records.Add((byte)((value >> 8) & 0xFF));
                records.Add((byte)(value & 0xFF));
            }
            else
            {
                records.Add((byte)(value & 0xFF));
                records.Add((byte)((value >> 8) & 0xFF));
                records.Add((byte)((value >> 16) & 0xFF));
                records.Add((byte)((value >> 24) & 0xFF));
            }
        }

        void WriteInt32(int value) => WriteUInt32((uint)value);

        // Optional sport message (global message 12) before records
        if (sportMsgSport.HasValue)
        {
            records.Add(0x41); // definition, local type 1
            records.Add(0x00); // reserved
            records.Add((byte)(bigEndian ? 1 : 0));
            WriteUInt16(12);   // global msg 12 (sport)
            records.Add(2);    // 2 fields
            records.Add(0); records.Add(1); records.Add(0x00); // sport (enum)
            records.Add(1); records.Add(1); records.Add(0x00); // sub_sport (enum)

            records.Add(0x01); // data, local type 1
            records.Add(sportMsgSport.Value);
            records.Add(sportMsgSubSport ?? 0xFF);
        }

        // Definition: local type 0, global message 20 (record) with timestamp, lat, lon, altitude [, enhanced_altitude]
        var fieldCount = (byte)(enhancedEle.HasValue ? 5 : 4);
        records.Add(0x40);
        records.Add(0x00);
        records.Add((byte)(bigEndian ? 1 : 0));
        WriteUInt16(20);
        records.Add(fieldCount);

        // Field 253: timestamp (uint32)
        records.Add(253); records.Add(4); records.Add(0x86);
        // Field 0: position_lat (sint32, semicircles)
        records.Add(0); records.Add(4); records.Add(0x85);
        // Field 1: position_long (sint32, semicircles)
        records.Add(1); records.Add(4); records.Add(0x85);
        // Field 2: altitude (uint16, scale 5, offset 500)
        records.Add(2); records.Add(2); records.Add(0x84);
        if (enhancedEle.HasValue)
        {
            // Field 78: enhanced_altitude (uint32, scale 5, offset 500)
            records.Add(78); records.Add(4); records.Add(0x86);
        }

        // Data record
        records.Add(0x00);

        // timestamp: seconds since FIT epoch
        var ts = (uint)(time - new DateTime(1989, 12, 31, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        WriteUInt32(ts);

        // lat & lon: semicircles (sint32) = deg * (2^31 / 180), or 0x7FFFFFFF invalid sentinel
        var latSemi = useInvalidGpsSentinel ? 0x7FFFFFFF : (int)(lat * (2147483648.0 / 180.0));
        var lonSemi = useInvalidGpsSentinel ? 0x7FFFFFFF : (int)(lon * (2147483648.0 / 180.0));
        WriteInt32(latSemi);
        WriteInt32(lonSemi);

        // altitude: FIT spec scale 5, offset 500 -> raw = (ele + 500) * 5
        var eleUnits = (ushort)((ele + 500.0) * 5.0);
        WriteUInt16(eleUnits);

        if (enhancedEle.HasValue)
        {
            var enhEleUnits = (uint)((enhancedEle.Value + 500.0) * 5.0);
            WriteUInt32(enhEleUnits);
        }

        // Optional session message (global message 18) after records (as in real FIT files)
        if (sessionSport.HasValue)
        {
            records.Add(0x42); // definition, local type 2
            records.Add(0x00); // reserved
            records.Add((byte)(bigEndian ? 1 : 0));
            WriteUInt16(18);   // global msg 18 (session)
            records.Add(2);    // 2 fields
            records.Add(5); records.Add(1); records.Add(0x00); // sport (enum)
            records.Add(6); records.Add(1); records.Add(0x00); // sub_sport (enum)

            records.Add(0x02); // data, local type 2
            records.Add(sessionSport.Value);
            records.Add(sessionSubSport ?? 0xFF);
        }

        var dataBytes = records.ToArray();

        // FIT header (always little-endian per FIT protocol specification)
        var dataSize = (uint)dataBytes.Length;
        var header = new byte[14];
        header[0] = 14;
        header[1] = 0x10;
        header[2] = 0x08;
        header[3] = 0x64;
        header[4] = (byte)(dataSize & 0xFF);
        header[5] = (byte)((dataSize >> 8) & 0xFF);
        header[6] = (byte)((dataSize >> 16) & 0xFF);
        header[7] = (byte)((dataSize >> 24) & 0xFF);
        header[8] = (byte)'.';
        header[9] = (byte)'F';
        header[10] = (byte)'I';
        header[11] = (byte)'T';
        header[12] = 0x00;
        header[13] = 0x00;

        return [.. header, .. dataBytes];
    }

    [Test]
    public async Task ParseFitAsync_WithGpsCoordinates_ReturnsLatitudeAndLongitude()
    {
        var fitBytes = BuildFitWithGps(
            lat: 47.6062,
            lon: -122.3321,
            ele: 50.0,
            time: new DateTime(2024, 1, 15, 10, 0, 0, DateTimeKind.Utc));
        using var stream = new MemoryStream(fitBytes);

        var points = await _service.ParseFitAsync(stream);

        Assert.That(points, Has.Exactly(1).Items);
        Assert.That(points[0].Latitude, Is.Not.Null);
        Assert.That(points[0].Longitude, Is.Not.Null);
        Assert.That(points[0].Latitude, Is.EqualTo(47.6062).Within(0.001));
        Assert.That(points[0].Longitude, Is.EqualTo(-122.3321).Within(0.001));
    }

    [Test]
    public async Task ParseFitAsync_BigEndianGpsAndElevation_DecodesCorrectly()
    {
        var fitBytes = BuildFitWithGps(
            lat: 45.38405,
            lon: -73.92235,
            ele: 29.2,
            time: new DateTime(2026, 7, 26, 17, 0, 0, DateTimeKind.Utc),
            bigEndian: true,
            sessionSport: 2,
            sessionSubSport: 0);
        using var stream = new MemoryStream(fitBytes);

        var points = await _service.ParseFitAsync(stream);

        Assert.That(points, Has.Exactly(1).Items);
        Assert.That(points[0].Latitude, Is.EqualTo(45.38405).Within(0.001));
        Assert.That(points[0].Longitude, Is.EqualTo(-73.92235).Within(0.001));
        Assert.That(points[0].Elevation, Is.EqualTo(29.2).Within(0.2));
        Assert.That(points[0].Sport, Is.EqualTo("Cycling"));
    }

    [Test]
    public async Task ParseFitAsync_InvalidGpsSentinel_ReturnsNullCoordinates()
    {
        var fitBytes = BuildFitWithGps(
            lat: 0,
            lon: 0,
            ele: 100.0,
            time: new DateTime(2026, 7, 26, 17, 0, 0, DateTimeKind.Utc),
            bigEndian: true,
            useInvalidGpsSentinel: true);
        using var stream = new MemoryStream(fitBytes);

        var points = await _service.ParseFitAsync(stream);

        Assert.That(points, Has.Exactly(1).Items);
        Assert.That(points[0].Latitude, Is.Null);
        Assert.That(points[0].Longitude, Is.Null);
    }

    [Test]
    public async Task ParseFitAsync_WithGpsCoordinates_ReturnsElevation()
    {
        var fitBytes = BuildFitWithGps(
            lat: 47.6062,
            lon: -122.3321,
            ele: 100.5,
            time: new DateTime(2024, 1, 15, 10, 0, 0, DateTimeKind.Utc));
        using var stream = new MemoryStream(fitBytes);

        var points = await _service.ParseFitAsync(stream);

        Assert.That(points[0].Elevation, Is.Not.Null);
        Assert.That(points[0].Elevation, Is.EqualTo(100.5).Within(0.2));
    }

    [Test]
    public async Task ParseFitAsync_EnhancedAltitude_TakesPrecedenceOverStandardAltitude()
    {
        var fitBytes = BuildFitWithGps(
            lat: 45.38405,
            lon: -73.92235,
            ele: 20.0,
            time: new DateTime(2026, 7, 26, 17, 0, 0, DateTimeKind.Utc),
            bigEndian: true,
            enhancedEle: 123.4);
        using var stream = new MemoryStream(fitBytes);

        var points = await _service.ParseFitAsync(stream);

        Assert.That(points[0].Elevation, Is.EqualTo(123.4).Within(0.2));
    }

    [Test]
    public async Task ParseFitAsync_SportMessageFallback_ExtractsActivityType()
    {
        var fitBytes = BuildFitWithGps(
            lat: 45.38405,
            lon: -73.92235,
            ele: 30.0,
            time: new DateTime(2026, 7, 26, 17, 0, 0, DateTimeKind.Utc),
            bigEndian: true,
            sportMsgSport: 1,
            sportMsgSubSport: 0);
        using var stream = new MemoryStream(fitBytes);

        var points = await _service.ParseFitAsync(stream);

        Assert.That(points[0].Sport, Is.EqualTo("Running"));
    }

    [Test]
    public async Task ParseFitAsync_BigEndianNordicSkiFile_ParsesValidGpsAndSport()
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "Morning_Nordic_Ski_part_1_.fit");
        if (!File.Exists(path))
            Assert.Ignore("Morning_Nordic_Ski_part_1_.fit not found");

        await using var stream = File.OpenRead(path);
        var points = await _service.ParseFitAsync(stream);

        var gpsPoints = points.Where(p => p.Latitude.HasValue && p.Longitude.HasValue).ToList();

        Assert.That(gpsPoints.Count, Is.GreaterThan(0),
            "FIT file should contain GPS coordinates to be importable as activity");
        Assert.That(gpsPoints.All(p => p.Latitude is >= 45.0 and <= 46.0), Is.True,
            "All decoded latitudes should be in the expected region (not corrupted by endianness)");
        Assert.That(gpsPoints.All(p => p.Longitude is >= -75.0 and <= -73.0), Is.True,
            "All decoded longitudes should be in the expected region (not corrupted by endianness)");
        Assert.That(points[0].Sport, Is.EqualTo("Nordic Ski"));
    }

    [Test]
    public async Task ParseFitAsync_LittleEndianVirtualRideFile_ParsesValidGpsElevationAndSport()
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "sample-A.fit");
        if (!File.Exists(path))
            Assert.Ignore("sample-A.fit not found");

        await using var stream = File.OpenRead(path);
        var points = await _service.ParseFitAsync(stream);

        var gpsPoints = points.Where(p => p.Latitude.HasValue && p.Longitude.HasValue).ToList();

        Assert.That(gpsPoints.Count, Is.GreaterThan(0));
        Assert.That(gpsPoints.All(p => p.Latitude is >= 45.0 and <= 46.0), Is.True);
        Assert.That(gpsPoints.All(p => p.Longitude is >= -75.0 and <= -73.0), Is.True);
        Assert.That(points.Where(p => p.Elevation.HasValue).All(p => p.Elevation is >= 0 and <= 200), Is.True);
        Assert.That(points[0].Sport, Is.EqualTo("Virtual Ride"));
    }

    [Test]
    public async Task ParseFitAsync_IndoorRideFile_HasNoGpsAndDetectsIndoorCycling()
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "Ride_heart-rate.fit");
        if (!File.Exists(path))
            Assert.Ignore("Ride_heart-rate.fit not found");

        await using var stream = File.OpenRead(path);
        var points = await _service.ParseFitAsync(stream);

        Assert.That(points.Count, Is.GreaterThan(0));
        Assert.That(points.Count(p => p.Latitude.HasValue || p.Longitude.HasValue), Is.EqualTo(0),
            "Indoor FIT file with 0x7FFFFFFF sentinels should not produce GPS coordinates");
        Assert.That(points[0].Sport, Is.EqualTo("Indoor Cycling"));
    }

    [Test]
    public async Task ParseFitAsync_AntimeridianLongitudeIntMinValue_IsValidNegative180()
    {
        var fitBytes = BuildFitWithGps(
            lat: 45.0,
            lon: -180.0,
            ele: 10.0,
            time: new DateTime(2026, 7, 26, 17, 0, 0, DateTimeKind.Utc),
            bigEndian: true);
        using var stream = new MemoryStream(fitBytes);

        var points = await _service.ParseFitAsync(stream);

        Assert.That(points, Has.Exactly(1).Items);
        Assert.That(points[0].Latitude, Is.EqualTo(45.0).Within(0.001));
        Assert.That(points[0].Longitude, Is.EqualTo(-180.0).Within(0.0001));
    }

    [Test]
    public async Task ParseFitAsync_CompressedTimestampSessionMessage_ExtractsSport()
    {
        var records = new List<byte>();

        // Definition: local type 0, global msg 20 (record) with timestamp
        records.Add(0x40); records.Add(0x00); records.Add(0x00);
        records.Add(20); records.Add(0x00); records.Add(1);
        records.Add(253); records.Add(4); records.Add(0x86);

        // Data: local type 0, timestamp = 1_000_000
        records.Add(0x00);
        uint ts = 1_000_000;
        records.Add((byte)(ts & 0xFF));
        records.Add((byte)((ts >> 8) & 0xFF));
        records.Add((byte)((ts >> 16) & 0xFF));
        records.Add((byte)((ts >> 24) & 0xFF));

        // Definition: local type 1, global msg 18 (session) with timestamp (253), sport (5), sub_sport (6)
        records.Add(0x41); records.Add(0x00); records.Add(0x00);
        records.Add(18); records.Add(0x00); records.Add(3);
        records.Add(253); records.Add(4); records.Add(0x86);
        records.Add(5); records.Add(1); records.Add(0x00);
        records.Add(6); records.Add(1); records.Add(0x00);

        // Compressed timestamp header: bit7=1, localType=1 (bits 6..5 = 01 -> 0x20), timeOffset=5
        records.Add(0x80 | 0x20 | 0x05);
        // Timestamp (253) omitted in compressed payload; only sport=2 (Cycling), sub_sport=0
        records.Add(2);
        records.Add(0);

        var dataBytes = records.ToArray();
        var dataSize = (uint)dataBytes.Length;
        var header = new byte[14];
        header[0] = 14; header[1] = 0x10; header[2] = 0x08; header[3] = 0x64;
        header[4] = (byte)(dataSize & 0xFF);
        header[5] = (byte)((dataSize >> 8) & 0xFF);
        header[6] = (byte)((dataSize >> 16) & 0xFF);
        header[7] = (byte)((dataSize >> 24) & 0xFF);
        header[8] = (byte)'.'; header[9] = (byte)'F'; header[10] = (byte)'I'; header[11] = (byte)'T';

        using var stream = new MemoryStream([.. header, .. dataBytes]);
        var points = await _service.ParseFitAsync(stream);

        Assert.That(points, Has.Exactly(1).Items);
        Assert.That(points[0].Sport, Is.EqualTo("Cycling"));
    }

    [TestCase((byte)48, "Stair Stepper")]
    [TestCase((byte)62, "HIIT")]
    [TestCase((byte)49, null)]
    [TestCase((byte)53, null)]
    public async Task ParseFitAsync_FloorClimbingAndHiitUseCorrectFitSportIds(byte sportId, string? expectedSport)
    {
        var fitBytes = BuildFitWithGps(
            lat: 45.38405,
            lon: -73.92235,
            ele: 30.0,
            time: new DateTime(2026, 7, 26, 17, 0, 0, DateTimeKind.Utc),
            bigEndian: true,
            sessionSport: sportId);
        using var stream = new MemoryStream(fitBytes);

        var points = await _service.ParseFitAsync(stream);

        Assert.That(points, Has.Exactly(1).Items);
        Assert.That(points[0].Sport, Is.EqualTo(expectedSport));
    }
}