namespace WalkmanSync.Infrastructure;

public static class AppPaths
{
    public static string DataDirectory { get; } = ResolveDataDirectory();

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string DatabaseFile => Path.Combine(DataDirectory, "walkmansync.db");
    public static string FirmwareAllowlistFile => Path.Combine(DataDirectory, "firmware-allowlist.json");

    public static void EnsureCreated() => Directory.CreateDirectory(DataDirectory);

    private static string ResolveDataDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("WALKMANSYNC_DATA_DIR");
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WalkmanSync")
            : Path.GetFullPath(configured);
    }
}
