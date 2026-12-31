using Dapper;

namespace my_gpx_activities.ApiService.Data;

public interface IDatabaseInitializer
{
    Task InitializeAsync();
}

public class DatabaseInitializer : IDatabaseInitializer
{
    private readonly IDatabaseConnectionFactory _connectionFactory;
    private readonly ILogger<DatabaseInitializer> _logger;
    private const int MaxRetries = 10;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    public DatabaseInitializer(IDatabaseConnectionFactory connectionFactory, ILogger<DatabaseInitializer> logger)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    public async Task InitializeAsync()
    {
        for (int attempt = 1; attempt <= MaxRetries; attempt++)
        {
            try
            {
                _logger.LogInformation("Attempting to connect to database (attempt {Attempt}/{MaxRetries})...", attempt, MaxRetries);
                
                await using var connection = await _connectionFactory.CreateConnectionAsync();

                _logger.LogInformation("Connected to database. Initializing schema...");

                // Create activity_types table
                await connection.ExecuteAsync("""
                    CREATE TABLE IF NOT EXISTS activity_types (
                        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                        name VARCHAR(50) NOT NULL UNIQUE,
                        icon VARCHAR(50),
                        color VARCHAR(7),
                        is_default BOOLEAN NOT NULL DEFAULT FALSE,
                        created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
                    );
                    """);

                // Create activities table
                await connection.ExecuteAsync("""
                    CREATE TABLE IF NOT EXISTS activities (
                        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                        title VARCHAR(200) NOT NULL,
                        start_date_time TIMESTAMP WITH TIME ZONE NOT NULL,
                        end_date_time TIMESTAMP WITH TIME ZONE NOT NULL,
                        activity_type VARCHAR(50) NOT NULL,
                        distance_meters DOUBLE PRECISION NOT NULL DEFAULT 0,
                        elevation_gain_meters DOUBLE PRECISION NOT NULL DEFAULT 0,
                        elevation_loss_meters DOUBLE PRECISION NOT NULL DEFAULT 0,
                        average_speed_ms DOUBLE PRECISION NOT NULL DEFAULT 0,
                        max_speed_ms DOUBLE PRECISION NOT NULL DEFAULT 0,
                        track_point_count INTEGER NOT NULL DEFAULT 0,
                        track_coordinates_json JSONB,
                        track_data_json JSONB,
                        created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
                    );
                    """);

                // Migrate existing tables: add track_data_json and weather_data if missing
                await connection.ExecuteAsync("""
                    ALTER TABLE activities ADD COLUMN IF NOT EXISTS track_data_json JSONB;
                    ALTER TABLE activities ADD COLUMN IF NOT EXISTS weather_data JSONB;
                    ALTER TABLE activities ADD COLUMN IF NOT EXISTS source VARCHAR(20) NOT NULL DEFAULT 'Upload';
                    ALTER TABLE activities ADD COLUMN IF NOT EXISTS is_indoor BOOLEAN NOT NULL DEFAULT FALSE;
                    ALTER TABLE activities ADD COLUMN IF NOT EXISTS external_id TEXT;
                    """);

                // Create index on activities for faster queries
                await connection.ExecuteAsync("""
                    CREATE INDEX IF NOT EXISTS idx_activities_start_date ON activities(start_date_time DESC);
                    CREATE INDEX IF NOT EXISTS idx_activities_activity_type ON activities(activity_type);
                    CREATE UNIQUE INDEX IF NOT EXISTS idx_activities_external_id ON activities(external_id) WHERE external_id IS NOT NULL;
                    """);

                await connection.ExecuteAsync("""
                    CREATE TABLE IF NOT EXISTS daily_wellness (
                        date DATE PRIMARY KEY,
                        weight_kg DOUBLE PRECISION,
                        weight_source VARCHAR(20),
                        sleep_seconds INTEGER,
                        sleep_score DOUBLE PRECISION,
                        resting_hr DOUBLE PRECISION,
                        hrv DOUBLE PRECISION,
                        steps INTEGER,
                        updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
                    );
                    """);

                await connection.ExecuteAsync("""
                    CREATE TABLE IF NOT EXISTS app_settings (
                        key TEXT PRIMARY KEY,
                        value TEXT NOT NULL
                    );
                    """);

                await connection.ExecuteAsync("""
                    CREATE TABLE IF NOT EXISTS intervals_sync_status (
                        id INTEGER PRIMARY KEY CHECK (id = 1),
                        last_success_at TIMESTAMP WITH TIME ZONE,
                        last_attempt_at TIMESTAMP WITH TIME ZONE,
                        last_attempt_status TEXT NOT NULL DEFAULT 'Never',
                        last_error TEXT,
                        last_wellness_count INTEGER NOT NULL DEFAULT 0,
                        last_activities_imported INTEGER NOT NULL DEFAULT 0,
                        last_activities_skipped INTEGER NOT NULL DEFAULT 0
                    );
                    INSERT INTO intervals_sync_status(id) VALUES (1) ON CONFLICT DO NOTHING;
                    """);

                await connection.ExecuteAsync("""
                    CREATE TABLE IF NOT EXISTS weekly_goals (
                        id UUID PRIMARY KEY,
                        name VARCHAR(100) NOT NULL,
                        target_sessions INTEGER NOT NULL CHECK (target_sessions > 0),
                        activity_types TEXT[] NOT NULL,
                        sort_order INTEGER NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS app_seed_markers (
                        name TEXT PRIMARY KEY
                    );
                    WITH seed AS (
                        INSERT INTO app_seed_markers (name) VALUES ('weekly-goals-v1')
                        ON CONFLICT DO NOTHING RETURNING name
                    )
                    INSERT INTO weekly_goals (id, name, target_sessions, activity_types, sort_order)
                    SELECT gen_random_uuid(), defaults.name, defaults.target, defaults.types, defaults.sort_order
                    FROM seed CROSS JOIN (VALUES
                        ('Strength', 3, ARRAY['Strength']::TEXT[], 0),
                        ('Cycling', 3, ARRAY['Cycle', 'Indoor Cycling']::TEXT[], 1),
                        ('Walks / Cardio', 4, ARRAY['Walk']::TEXT[], 2)
                    ) AS defaults(name, target, types, sort_order);
                    """);

                // Create import_errors table
                await connection.ExecuteAsync("""
                    CREATE TABLE IF NOT EXISTS import_errors (
                        id SERIAL PRIMARY KEY,
                        source TEXT NOT NULL,
                        external_id TEXT,
                        message TEXT,
                        created_at TIMESTAMP WITH TIME ZONE DEFAULT NOW()
                    );
                    """);

                // Create activity_records table
                await connection.ExecuteAsync("""
                    CREATE TABLE IF NOT EXISTS activity_records (
                        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                        activity_id UUID NOT NULL REFERENCES activities(id) ON DELETE CASCADE,
                        activity_type VARCHAR(50) NOT NULL,
                        metric VARCHAR(50) NOT NULL,
                        value DOUBLE PRECISION NOT NULL,
                        year INT,
                        achieved_at TIMESTAMP WITH TIME ZONE NOT NULL,
                        created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
                        UNIQUE (activity_type, metric, year)
                    );
                    CREATE INDEX IF NOT EXISTS idx_records_activity_type ON activity_records(activity_type);
                    CREATE INDEX IF NOT EXISTS idx_records_activity_id ON activity_records(activity_id);
                    """);

                // Create activity_best_segments table
                await connection.ExecuteAsync("""
                    CREATE TABLE IF NOT EXISTS activity_best_segments (
                        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                        activity_id UUID NOT NULL REFERENCES activities(id) ON DELETE CASCADE,
                        distance_meters INT NOT NULL,
                        speed_ms DOUBLE PRECISION NOT NULL,
                        total_time_seconds DOUBLE PRECISION NOT NULL,
                        start_track_point_index INT NOT NULL,
                        end_track_point_index INT NOT NULL,
                        created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
                    );
                    CREATE INDEX IF NOT EXISTS idx_best_segments_activity_id ON activity_best_segments(activity_id);
                    """);

                await SeedDefaultActivityTypesAsync(connection);

                _logger.LogInformation("Database schema initialized successfully");
                return; // Success - exit the retry loop
            }
            catch (Exception ex) when (attempt < MaxRetries)
            {
                _logger.LogWarning(ex, "Failed to connect to database on attempt {Attempt}/{MaxRetries}. Retrying in {Delay} seconds...", 
                    attempt, MaxRetries, RetryDelay.TotalSeconds);
                await Task.Delay(RetryDelay);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to initialize database schema after {MaxRetries} attempts", MaxRetries);
                throw;
            }
        }
    }

    private async Task SeedDefaultActivityTypesAsync(System.Data.IDbConnection connection)
    {
        var defaultTypes = new[]
        {
            new { Name = "Run", Icon = "directions_run", Color = "#FF5722", IsDefault = true },
            new { Name = "Nordic Ski", Icon = "downhill_skiing", Color = "#2196F3", IsDefault = true },
            new { Name = "Kayak", Icon = "kayaking", Color = "#4CAF50", IsDefault = true },
            new { Name = "Walk", Icon = "directions_walk", Color = "#FF9800", IsDefault = true },
            new { Name = "Cycle", Icon = "directions_bike", Color = "#9C27B0", IsDefault = true },
            new { Name = "Hike", Icon = "hiking", Color = "#795548", IsDefault = true },
            new { Name = "Swim", Icon = "pool", Color = "#00BCD4", IsDefault = true },
            new { Name = "Strength", Icon = "fitness_center", Color = "#E91E63", IsDefault = true },
            new { Name = "Indoor Cycling", Icon = "directions_bike", Color = "#673AB7", IsDefault = true }
        };

        foreach (var activityType in defaultTypes)
        {
            await connection.ExecuteAsync("""
                INSERT INTO activity_types (name, icon, color, is_default)
                VALUES (@Name, @Icon, @Color, @IsDefault)
                ON CONFLICT (name) DO NOTHING
                """, activityType);
        }
    }
}
