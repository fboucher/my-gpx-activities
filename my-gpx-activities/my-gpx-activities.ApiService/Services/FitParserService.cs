namespace my_gpx_activities.ApiService.Services;

public record FitDataPoint(
    DateTime Timestamp,
    int? HeartRate,
    int? Cadence,
    double? Latitude = null,
    double? Longitude = null,
    double? Elevation = null,
    string? Sport = null);

public interface IFitParserService
{
    Task<List<FitDataPoint>> ParseFitAsync(Stream fitStream);
}

public class FitParserService : IFitParserService
{
    // FIT protocol epoch: December 31, 1989, 00:00:00 UTC
    private static readonly DateTime FitEpoch = new DateTime(1989, 12, 31, 0, 0, 0, DateTimeKind.Utc);
    private const double SemicirclesToDegrees = 180.0 / 2147483648.0;
    private const int FitInvalidSint32 = 0x7FFFFFFF;
    private const ushort FitInvalidUint16 = 0xFFFF;
    private const uint FitInvalidUint32 = 0xFFFFFFFF;
    private const byte FitInvalidUint8 = 0xFF;

    private record FieldDef(int FieldDefNum, int Size);
    private record LocalMessageDef(int GlobalMessageNumber, bool BigEndian, List<FieldDef> Fields);

    public async Task<List<FitDataPoint>> ParseFitAsync(Stream fitStream)
    {
        using var ms = new MemoryStream();
        await fitStream.CopyToAsync(ms);
        var data = ms.ToArray();

        if (data.Length < 14)
            throw new InvalidDataException("FIT file is too small to be valid.");

        if (data[8] != '.' || data[9] != 'F' || data[10] != 'I' || data[11] != 'T')
            throw new InvalidDataException("Not a valid FIT file (missing .FIT magic bytes).");

        var headerSize = data[0];
        var dataSize = BitConverter.ToInt32(data, 4);
        var dataEnd = Math.Min(headerSize + dataSize, data.Length);

        var definitions = new Dictionary<int, LocalMessageDef>();
        var results = new List<FitDataPoint>();
        uint lastTimestamp = 0;
        byte? sessionSport = null;
        byte? sessionSubSport = null;
        byte? sportMsgSport = null;
        byte? sportMsgSubSport = null;
        int pos = headerSize;

        while (pos < dataEnd)
        {
            var recordHeader = data[pos++];

            if ((recordHeader & 0x80) != 0)
            {
                // Compressed timestamp header: timestamp is NOT in the data payload
                var localType = (recordHeader >> 5) & 0x03;
                var timeOffset = (uint)(recordHeader & 0x1F);
                var timestamp = (lastTimestamp & 0xFFFFFFE0) | timeOffset;
                if (timestamp < lastTimestamp) timestamp += 32;
                lastTimestamp = timestamp;

                if (!definitions.TryGetValue(localType, out var compDef))
                    break;

                if (compDef.GlobalMessageNumber == 20)
                {
                    var point = ReadRecordFields(data, ref pos, compDef, isCompressed: true, compressedTimestamp: timestamp, ref lastTimestamp);
                    if (point != null)
                        results.Add(point);
                }
                else if (compDef.GlobalMessageNumber == 18) // FIT session message
                {
                    ReadSportFields(data, ref pos, compDef, dataEnd, isCompressed: true, sportFieldNum: 5, subSportFieldNum: 6, ref sessionSport, ref sessionSubSport);
                }
                else if (compDef.GlobalMessageNumber == 12) // FIT sport message
                {
                    ReadSportFields(data, ref pos, compDef, dataEnd, isCompressed: true, sportFieldNum: 0, subSportFieldNum: 1, ref sportMsgSport, ref sportMsgSubSport);
                }
                else
                {
                    foreach (var field in compDef.Fields)
                        if (field.FieldDefNum != 253) pos += field.Size;
                }
                continue;
            }

            var isDefinition = (recordHeader & 0x40) != 0;
            var hasDeveloperFields = (recordHeader & 0x20) != 0;
            var localMsgType = recordHeader & 0x0F;

            if (isDefinition)
            {
                if (pos + 5 > dataEnd)
                    break;

                pos++; // reserved byte
                var bigEndian = data[pos++] == 1;
                var globalMsgNum = ReadUInt16(data, pos, bigEndian);
                pos += 2;
                var numFields = data[pos++];

                var fields = new List<FieldDef>(numFields);
                for (int i = 0; i < numFields && pos + 3 <= dataEnd; i++)
                {
                    var fieldDefNum = data[pos++];
                    var fieldSize = data[pos++];
                    pos++; // base type byte
                    fields.Add(new FieldDef(fieldDefNum, fieldSize));
                }

                if (hasDeveloperFields && pos < dataEnd)
                {
                    var numDevFields = data[pos++];
                    for (int i = 0; i < numDevFields && pos + 3 <= dataEnd; i++)
                    {
                        pos++; // field number
                        var fieldSize = data[pos++];
                        pos++; // developer data index
                        fields.Add(new FieldDef(-1, fieldSize));
                    }
                }

                definitions[localMsgType] = new LocalMessageDef(globalMsgNum, bigEndian, fields);
            }
            else
            {
                if (!definitions.TryGetValue(localMsgType, out var def))
                    break; // cannot parse further without definition

                var payloadSize = def.Fields.Sum(f => f.Size);
                if (pos + payloadSize > dataEnd)
                    break;

                if (def.GlobalMessageNumber == 20) // FIT record message
                {
                    var point = ReadRecordFields(data, ref pos, def, isCompressed: false, compressedTimestamp: 0, ref lastTimestamp);
                    if (point != null)
                        results.Add(point);
                }
                else if (def.GlobalMessageNumber == 18) // FIT session message
                {
                    ReadSportFields(data, ref pos, def, dataEnd, isCompressed: false, sportFieldNum: 5, subSportFieldNum: 6, ref sessionSport, ref sessionSubSport);
                }
                else if (def.GlobalMessageNumber == 12) // FIT sport message
                {
                    ReadSportFields(data, ref pos, def, dataEnd, isCompressed: false, sportFieldNum: 0, subSportFieldNum: 1, ref sportMsgSport, ref sportMsgSubSport);
                }
                else
                {
                    pos += payloadSize;
                }
            }
        }

        // Session message (global 18) is the canonical sport source; fall back to sport message (global 12)
        var detectedSport = MapFitSport(sessionSport ?? sportMsgSport, sessionSport.HasValue ? sessionSubSport : sportMsgSubSport);
        if (detectedSport != null && results.Count > 0)
        {
            for (int i = 0; i < results.Count; i++)
            {
                results[i] = results[i] with { Sport = detectedSport };
            }
        }

        return results;
    }

    private static void ReadSportFields(
        byte[] data,
        ref int pos,
        LocalMessageDef def,
        int dataEnd,
        bool isCompressed,
        int sportFieldNum,
        int subSportFieldNum,
        ref byte? sport,
        ref byte? subSport)
    {
        foreach (var field in def.Fields)
        {
            if (isCompressed && field.FieldDefNum == 253)
                continue; // timestamp not present in compressed payload

            if (pos + field.Size > dataEnd)
            {
                pos = dataEnd;
                return;
            }

            if (field.FieldDefNum == sportFieldNum && field.Size == 1 && data[pos] != FitInvalidUint8)
                sport ??= data[pos];
            else if (field.FieldDefNum == subSportFieldNum && field.Size == 1 && data[pos] != FitInvalidUint8)
                subSport ??= data[pos];

            pos += field.Size;
        }
    }

    private static FitDataPoint? ReadRecordFields(
        byte[] data,
        ref int pos,
        LocalMessageDef def,
        bool isCompressed,
        uint compressedTimestamp,
        ref uint lastTimestamp)
    {
        uint? timestamp = isCompressed ? compressedTimestamp : null;
        int? heartRate = null;
        int? cadence = null;
        double? lat = null;
        double? lon = null;
        double? altitude = null;
        double? enhancedAltitude = null;

        foreach (var field in def.Fields)
        {
            if (isCompressed && field.FieldDefNum == 253)
                continue; // timestamp not present in compressed payload

            if (pos + field.Size > data.Length)
                return null;

            if (field.FieldDefNum == 253 && field.Size == 4) // timestamp
            {
                var raw = ReadUInt32(data, pos, def.BigEndian);
                if (raw != FitInvalidUint32)
                    timestamp = raw;
            }
            else if (field.FieldDefNum == 3 && field.Size == 1) // heart_rate
            {
                heartRate = data[pos] != FitInvalidUint8 ? data[pos] : null;
            }
            else if (field.FieldDefNum == 4 && field.Size == 1) // cadence
            {
                cadence = data[pos] != FitInvalidUint8 ? data[pos] : null;
            }
            else if (field.FieldDefNum == 0 && field.Size == 4) // position_lat (semicircles, sint32)
            {
                var raw = ReadInt32(data, pos, def.BigEndian);
                if (raw != FitInvalidSint32)
                {
                    var deg = raw * SemicirclesToDegrees;
                    if (deg is >= -90.0 and <= 90.0)
                        lat = deg;
                }
            }
            else if (field.FieldDefNum == 1 && field.Size == 4) // position_long (semicircles, sint32)
            {
                var raw = ReadInt32(data, pos, def.BigEndian);
                if (raw != FitInvalidSint32)
                {
                    var deg = raw * SemicirclesToDegrees;
                    if (deg is >= -180.0 and <= 180.0)
                        lon = deg;
                }
            }
            else if (field.FieldDefNum == 2 && field.Size == 2) // altitude (uint16, scale 5, offset 500)
            {
                var raw = ReadUInt16(data, pos, def.BigEndian);
                if (raw != FitInvalidUint16)
                    altitude = raw / 5.0 - 500.0;
            }
            else if (field.FieldDefNum == 78 && field.Size == 4) // enhanced_altitude (uint32, scale 5, offset 500)
            {
                var raw = ReadUInt32(data, pos, def.BigEndian);
                if (raw != FitInvalidUint32)
                    enhancedAltitude = raw / 5.0 - 500.0;
            }

            pos += field.Size;
        }

        if (!timestamp.HasValue)
            return null;

        lastTimestamp = timestamp.Value;
        var dt = FitEpoch.AddSeconds(timestamp.Value);
        var elevation = enhancedAltitude ?? altitude;
        return new FitDataPoint(dt, heartRate, cadence, lat, lon, elevation);
    }

    private static ushort ReadUInt16(byte[] data, int pos, bool bigEndian) =>
        bigEndian
            ? (ushort)((data[pos] << 8) | data[pos + 1])
            : (ushort)(data[pos] | (data[pos + 1] << 8));

    private static int ReadInt32(byte[] data, int pos, bool bigEndian) =>
        bigEndian
            ? (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3]
            : data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16) | (data[pos + 3] << 24);

    private static uint ReadUInt32(byte[] data, int pos, bool bigEndian) =>
        (uint)ReadInt32(data, pos, bigEndian);

    internal static string? MapFitSport(byte? sport, byte? subSport)
    {
        if (!sport.HasValue)
            return null;

        return sport.Value switch
        {
            1 => "Running",
            2 => subSport switch
            {
                58 => "Virtual Ride",     // virtual_activity
                6 => "Indoor Cycling",    // indoor_cycling
                _ => "Cycling"
            },
            3 => "Transition",
            4 => "Workout",               // fitness_equipment
            5 => "Swimming",
            6 => "Basketball",
            7 => "Soccer",
            8 => "Tennis",
            10 => subSport switch         // training
            {
                43 => "Yoga",
                20 => "Weight Training",  // strength_training
                _ => "Workout"
            },
            11 => "Walking",
            12 => "Nordic Ski",           // cross_country_skiing
            13 => "Alpine Ski",           // alpine_skiing
            14 => "Snowboard",            // snowboarding
            15 => "Rowing",
            16 => "Mountaineering",
            17 => "Hiking",
            18 => "Multisport",
            19 => "Paddling",
            21 => "E-Bike Ride",          // e_biking
            31 => "Rock Climbing",
            35 => "Snowshoe",             // snowshoeing
            37 => "Stand Up Paddling",
            41 => "Kayak",                // kayaking
            42 => "Rafting",
            43 => "Windsurf",
            44 => "Kitesurf",
            48 => "Stair Stepper",        // floor_climbing
            62 => "HIIT",
            _ => null
        };
    }
}
