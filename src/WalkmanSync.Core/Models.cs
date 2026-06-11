namespace WalkmanSync.Core;

public sealed record SpotifyToken(
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresAt,
    string TokenType = "Bearer")
{
    public bool IsExpiring(TimeSpan? margin = null) =>
        ExpiresAt <= DateTimeOffset.UtcNow.Add(margin ?? TimeSpan.FromMinutes(2));
}

public sealed record SpotifyTrack(
    string SpotifyId,
    string Title,
    IReadOnlyList<string> Artists,
    string Album,
    int DurationMs,
    string? Isrc,
    int DiscNumber,
    int TrackNumber,
    string? SpotifyUri = null)
{
    public string PrimaryArtist => Artists.FirstOrDefault() ?? "Unknown Artist";
}

public sealed record SpotifyPlaylist(
    string Id,
    string Name,
    string? Description,
    int TrackCount,
    bool IsCollaborative);

public sealed record PlaylistSelection(
    string Id,
    string Name,
    IReadOnlyList<SpotifyTrack> Tracks);

public sealed record LidarrStatus(string Version, string AppName, string InstanceName);

public sealed record LidarrAlbumCandidate(
    int? Id,
    string Title,
    string Artist,
    string? ForeignAlbumId,
    bool IsMonitored,
    string? SourcePayload = null);

public sealed record LidarrTrackFile(
    int Id,
    int ArtistId,
    int AlbumId,
    string Path,
    long Size,
    string Title,
    IReadOnlyList<string> Artists,
    string Album,
    int DurationMs,
    string? Isrc,
    string Extension);

public enum MatchDisposition
{
    Matched,
    Ambiguous,
    Missing,
    ManuallySelected
}

public sealed record TrackMatch(
    SpotifyTrack Source,
    MatchDisposition Disposition,
    LidarrTrackFile? File,
    double Score,
    IReadOnlyList<LidarrTrackFile> Alternatives,
    string Reason);

public sealed record WalkmanStorage(
    string Id,
    string DisplayName,
    string RootPath,
    long TotalBytes,
    long FreeBytes,
    bool IsLikelyWalkman,
    bool IsSdCard);

public sealed record DeviceIdentity(
    string? Model,
    string? SerialNumber,
    string? ProductId,
    uint? ModelId,
    uint? Destination,
    string? FirmwareUpdateName,
    string Source,
    string? Warning = null);

public sealed record SyncSource(
    string PlaylistName,
    int PlaylistIndex,
    SpotifyTrack Track,
    LidarrTrackFile File);

public sealed record SyncItem(
    int TrackFileId,
    string SourceName,
    string RelativeDestination,
    long Size,
    IReadOnlyList<string> Playlists);

public sealed record PlaylistPlan(
    string Name,
    IReadOnlyList<string> RelativeTrackPaths);

public sealed record SyncPlan(
    string StorageRoot,
    IReadOnlyList<SyncItem> Items,
    IReadOnlyList<PlaylistPlan> Playlists,
    long RequiredBytes,
    long AvailableBytes,
    IReadOnlyList<string> Warnings)
{
    public bool HasCapacity => RequiredBytes <= AvailableBytes;
}

public sealed record SyncProgress(
    string Operation,
    int Completed,
    int Total,
    long BytesCopied,
    long TotalBytes);

public sealed record SyncResult(
    int Copied,
    int Skipped,
    int Removed,
    long BytesCopied,
    IReadOnlyList<string> Errors);

public sealed record BackupResult(
    string Destination,
    int FileCount,
    long TotalBytes,
    string ManifestPath);

public sealed record FirmwarePackageInfo(
    string Path,
    string Sha256,
    long Size,
    bool IsExecutable,
    bool IsRecognized,
    string ValidationMessage);

public sealed record BridgeHealth(string Status, string LidarrStatus, DateTimeOffset Time);

public sealed record AppConnectionSettings
{
    public string SpotifyClientId { get; init; } = "";
    public string LidarrUrl { get; init; } = "";
    public string BridgeUrl { get; init; } = "";
    public string PreferredStorageRoot { get; init; } = "";
    public bool PruneManagedFiles { get; init; }
}

public sealed record ManagedFileEntry(
    int TrackFileId,
    string RelativePath,
    long Size,
    DateTimeOffset SyncedAt);

public sealed record SyncManifest(
    int Version,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ManagedFileEntry> Files,
    IReadOnlyList<string> Playlists);
