using System.Text.Json;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class AppServices
{
    public const string LidarrApiKeyCredential = "LidarrApiKey";
    public const string BridgeTokenCredential = "BridgeToken";
    public const string SpotifyTokenCredential = "SpotifyToken";

    public AppServices()
    {
        Settings = new SettingsStore();
        Credentials = new WindowsCredentialStore();
        Database = new AppDatabase();
        Spotify = new SpotifyClient();
        Matcher = new TrackMatcher();
        Devices = new WalkmanDeviceService();
        Planner = new SyncPlanner();
        Backups = new BackupService();
        Firmware = new FirmwareLauncher();
    }

    public SettingsStore Settings { get; }
    public ICredentialStore Credentials { get; }
    public IAppDatabase Database { get; }
    public ISpotifyClient Spotify { get; }
    public ITrackMatcher Matcher { get; }
    public IWalkmanDeviceService Devices { get; }
    public ISyncPlanner Planner { get; }
    public IBackupService Backups { get; }
    public FirmwareLauncher Firmware { get; }

    public ILidarrClient CreateLidarr(AppConnectionSettings settings) =>
        new LidarrClient(
            settings.LidarrUrl,
            Credentials.Read(LidarrApiKeyCredential)
                ?? throw new InvalidOperationException("Lidarr API key has not been saved."));

    public IBridgeClient CreateBridge(AppConnectionSettings settings) =>
        new BridgeClient(
            settings.BridgeUrl,
            Credentials.Read(BridgeTokenCredential)
                ?? throw new InvalidOperationException("Bridge token has not been saved."));

    public SpotifyToken? ReadSpotifyToken()
    {
        var value = Credentials.Read(SpotifyTokenCredential);
        return string.IsNullOrWhiteSpace(value) ? null : JsonSerializer.Deserialize<SpotifyToken>(value);
    }

    public void SaveSpotifyToken(SpotifyToken token) =>
        Credentials.Save(SpotifyTokenCredential, JsonSerializer.Serialize(token));
}
