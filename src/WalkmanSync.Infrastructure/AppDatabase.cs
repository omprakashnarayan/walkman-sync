using Microsoft.Data.Sqlite;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class AppDatabase : IAppDatabase
{
    private readonly string _connectionString;

    public AppDatabase(string? databaseFile = null)
    {
        AppPaths.EnsureCreated();
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFile ?? AppPaths.DatabaseFile,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        _connectionString = builder.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText =
            """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                created_utc TEXT NOT NULL,
                level TEXT NOT NULL,
                category TEXT NOT NULL,
                message TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS manual_matches (
                spotify_id TEXT PRIMARY KEY,
                track_file_id INTEGER NOT NULL,
                updated_utc TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RecordEventAsync(
        string level,
        string category,
        string message,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO events(created_utc, level, category, message) VALUES ($created, $level, $category, $message)";
        command.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$level", level);
        command.Parameters.AddWithValue("$category", category);
        command.Parameters.AddWithValue("$message", message);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetRecentEventsAsync(
        int count,
        CancellationToken cancellationToken = default)
    {
        var result = new List<string>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText =
            "SELECT created_utc, level, category, message FROM events ORDER BY id DESC LIMIT $count";
        command.Parameters.AddWithValue("$count", Math.Clamp(count, 1, 1000));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add($"{reader.GetString(0)} [{reader.GetString(1)}] {reader.GetString(2)}: {reader.GetString(3)}");
        }

        return result;
    }

    public async Task SaveManualMatchAsync(
        string spotifyId,
        int trackFileId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO manual_matches(spotify_id, track_file_id, updated_utc)
            VALUES ($spotify, $file, $updated)
            ON CONFLICT(spotify_id) DO UPDATE SET
                track_file_id = excluded.track_file_id,
                updated_utc = excluded.updated_utc
            """;
        command.Parameters.AddWithValue("$spotify", spotifyId);
        command.Parameters.AddWithValue("$file", trackFileId);
        command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<int?> GetManualMatchAsync(
        string spotifyId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = "SELECT track_file_id FROM manual_matches WHERE spotify_id = $spotify";
        command.Parameters.AddWithValue("$spotify", spotifyId);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is long id ? checked((int)id) : null;
    }
}
