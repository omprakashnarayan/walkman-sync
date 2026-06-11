namespace WalkmanSync.Core;

public interface ISpotifyClient
{
    Task<SpotifyToken> AuthenticateAsync(
        string clientId,
        CancellationToken cancellationToken = default);

    Task<SpotifyToken> RefreshAsync(
        string clientId,
        SpotifyToken token,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SpotifyTrack>> GetSavedTracksAsync(
        SpotifyToken token,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SpotifyPlaylist>> GetPlaylistsAsync(
        SpotifyToken token,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SpotifyTrack>> GetPlaylistTracksAsync(
        SpotifyToken token,
        string playlistId,
        CancellationToken cancellationToken = default);
}

public interface ILidarrClient
{
    Task<LidarrStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LidarrTrackFile>> GetTrackFilesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LidarrAlbumCandidate>> LookupAlbumsAsync(
        string query,
        CancellationToken cancellationToken = default);
    Task<int> AddAlbumAsync(
        LidarrAlbumCandidate album,
        int qualityProfileId,
        string rootFolderPath,
        CancellationToken cancellationToken = default);
    Task QueueAlbumSearchAsync(int albumId, CancellationToken cancellationToken = default);
}

public interface IBridgeClient
{
    Task<BridgeHealth> GetHealthAsync(CancellationToken cancellationToken = default);
    Task<Stream> OpenFileAsync(
        int trackFileId,
        long offset = 0,
        CancellationToken cancellationToken = default);
}

public interface ITrackMatcher
{
    IReadOnlyList<TrackMatch> Match(
        IReadOnlyList<SpotifyTrack> source,
        IReadOnlyList<LidarrTrackFile> library);
}

public interface IWalkmanDeviceService
{
    IReadOnlyList<WalkmanStorage> FindStorages();
    Task<DeviceIdentity> InspectAsync(
        WalkmanStorage storage,
        CancellationToken cancellationToken = default);
}

public interface ISyncPlanner
{
    SyncPlan CreatePlan(
        string storageRoot,
        IReadOnlyList<PlaylistSelection> playlists,
        IReadOnlyList<TrackMatch> matches);
}

public interface ISyncExecutor
{
    Task<SyncResult> ExecuteAsync(
        SyncPlan plan,
        bool pruneManagedFiles,
        IProgress<SyncProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface IBackupService
{
    Task<BackupResult> CreateAsync(
        WalkmanStorage storage,
        string destinationRoot,
        IProgress<SyncProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface IFirmwareLauncher
{
    Task<FirmwarePackageInfo> InspectPackageAsync(
        string packagePath,
        CancellationToken cancellationToken = default);

    Task LaunchAsync(
        FirmwarePackageInfo package,
        DeviceIdentity identity,
        bool backupConfirmed,
        bool stockRevertConfirmed,
        CancellationToken cancellationToken = default);
}

public interface ICredentialStore
{
    void Save(string key, string value);
    string? Read(string key);
    void Delete(string key);
}

public interface IAppDatabase
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task RecordEventAsync(string level, string category, string message, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetRecentEventsAsync(int count, CancellationToken cancellationToken = default);
    Task SaveManualMatchAsync(string spotifyId, int trackFileId, CancellationToken cancellationToken = default);
    Task<int?> GetManualMatchAsync(string spotifyId, CancellationToken cancellationToken = default);
}
