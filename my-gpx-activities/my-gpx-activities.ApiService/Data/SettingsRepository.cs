using System.Globalization;
using Dapper;

namespace my_gpx_activities.ApiService.Data;

public class SettingsRepository(IDatabaseConnectionFactory factory)
{
    public const string TargetWeightKey = "target_weight_kg";

    public async Task<double?> GetDoubleAsync(string key)
    {
        await using var connection = await factory.CreateConnectionAsync();
        var value = await connection.QuerySingleOrDefaultAsync<string>(
            "SELECT value FROM app_settings WHERE key = @Key", new { Key = key });
        return value is null ? null : double.Parse(value, CultureInfo.InvariantCulture);
    }

    public async Task SetDoubleAsync(string key, double? value)
    {
        await using var connection = await factory.CreateConnectionAsync();
        if (value is null)
        {
            await connection.ExecuteAsync("DELETE FROM app_settings WHERE key = @Key", new { Key = key });
            return;
        }

        await connection.ExecuteAsync("""
            INSERT INTO app_settings (key, value) VALUES (@Key, @Value)
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value
            """, new { Key = key, Value = value.Value.ToString("R", CultureInfo.InvariantCulture) });
    }
}
