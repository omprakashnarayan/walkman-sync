using System.Text.Json;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public async Task<AppConnectionSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        AppPaths.EnsureCreated();
        if (!File.Exists(AppPaths.SettingsFile))
        {
            return new AppConnectionSettings();
        }

        await using var stream = File.OpenRead(AppPaths.SettingsFile);
        return await JsonSerializer.DeserializeAsync<AppConnectionSettings>(stream, JsonOptions, cancellationToken)
            ?? new AppConnectionSettings();
    }

    public async Task SaveAsync(AppConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        AppPaths.EnsureCreated();
        var temporary = AppPaths.SettingsFile + ".tmp";
        await using (var stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken);
        }

        File.Move(temporary, AppPaths.SettingsFile, true);
    }
}
