using System.Text;
using System.Text.Json;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class SyncExecutor(IBridgeClient bridgeClient) : ISyncExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<SyncResult> ExecuteAsync(
        SyncPlan plan,
        bool pruneManagedFiles,
        IProgress<SyncProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!plan.HasCapacity)
        {
            throw new InvalidOperationException("The selected Walkman storage does not have enough free space.");
        }

        var manifestPath = PathSafety.CombineUnderRoot(plan.StorageRoot, Path.Combine(".walkman-sync", "manifest.json"));
        var previous = await ReadManifestAsync(manifestPath, cancellationToken);
        var copied = 0;
        var skipped = 0;
        var removed = 0;
        long bytesCopied = 0;
        var errors = new List<string>();

        for (var index = 0; index < plan.Items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = plan.Items[index];
            var destination = PathSafety.CombineUnderRoot(plan.StorageRoot, item.RelativeDestination);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (File.Exists(destination) && new FileInfo(destination).Length == item.Size)
                {
                    skipped++;
                }
                else
                {
                    var partial = destination + ".partial";
                    var offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
                    if (offset > item.Size)
                    {
                        File.Delete(partial);
                        offset = 0;
                    }

                    if (offset < item.Size)
                    {
                        await using var source = await bridgeClient.OpenFileAsync(
                            item.TrackFileId,
                            offset,
                            cancellationToken);
                        await using var output = new FileStream(
                            partial,
                            FileMode.Append,
                            FileAccess.Write,
                            FileShare.None,
                            1024 * 128,
                            FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.WriteThrough);
                        var buffer = new byte[1024 * 128];
                        int read;
                        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                        {
                            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            bytesCopied += read;
                            progress?.Report(new SyncProgress(
                                $"Copying {item.SourceName}",
                                index,
                                plan.Items.Count,
                                bytesCopied,
                                plan.RequiredBytes));
                        }

                        await output.FlushAsync(cancellationToken);
                    }
                    if (new FileInfo(partial).Length != item.Size)
                    {
                        throw new IOException(
                            $"Downloaded size for {item.SourceName} did not match Lidarr metadata.");
                    }

                    File.Move(partial, destination, true);
                    copied++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                errors.Add($"{item.SourceName}: {exception.Message}");
            }

            progress?.Report(new SyncProgress(
                item.SourceName,
                index + 1,
                plan.Items.Count,
                bytesCopied,
                plan.RequiredBytes));
        }

        foreach (var playlist in plan.Playlists)
        {
            try
            {
                var playlistFile = PathSafety.CombineUnderRoot(
                    plan.StorageRoot,
                    Path.Combine("MUSIC", $"{PathSafety.SafeSegment(playlist.Name, 120)}.m3u"));
                var lines = new[] { "#EXTM3U" }.Concat(playlist.RelativeTrackPaths);
                var temporary = playlistFile + ".tmp";
                await File.WriteAllLinesAsync(
                    temporary,
                    lines,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                    cancellationToken);
                File.Move(temporary, playlistFile, true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                errors.Add($"Playlist {playlist.Name}: {exception.Message}");
            }
        }

        var currentPaths = plan.Items
            .Select(item => item.RelativeDestination)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (pruneManagedFiles)
        {
            foreach (var oldFile in previous.Files.Where(file => !currentPaths.Contains(file.RelativePath)))
            {
                var oldPath = PathSafety.CombineUnderRoot(plan.StorageRoot, oldFile.RelativePath);
                if (File.Exists(oldPath))
                {
                    File.Delete(oldPath);
                    removed++;
                }
            }

            var currentPlaylists = plan.Playlists
                .Select(playlist => playlist.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var oldPlaylist in previous.Playlists.Where(name => !currentPlaylists.Contains(name)))
            {
                var oldPlaylistPath = PathSafety.CombineUnderRoot(
                    plan.StorageRoot,
                    Path.Combine("MUSIC", $"{PathSafety.SafeSegment(oldPlaylist, 120)}.m3u"));
                if (File.Exists(oldPlaylistPath))
                {
                    File.Delete(oldPlaylistPath);
                    removed++;
                }
            }
        }

        var manifest = new SyncManifest(
            1,
            DateTimeOffset.UtcNow,
            plan.Items
                .Where(item => File.Exists(PathSafety.CombineUnderRoot(plan.StorageRoot, item.RelativeDestination)))
                .Select(item => new ManagedFileEntry(
                    item.TrackFileId,
                    item.RelativeDestination,
                    item.Size,
                    DateTimeOffset.UtcNow))
                .ToArray(),
            plan.Playlists.Select(playlist => playlist.Name).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
        var manifestTemporary = manifestPath + ".tmp";
        await File.WriteAllTextAsync(
            manifestTemporary,
            JsonSerializer.Serialize(manifest, JsonOptions),
            cancellationToken);
        File.Move(manifestTemporary, manifestPath, true);

        return new SyncResult(copied, skipped, removed, bytesCopied, errors);
    }

    private static async Task<SyncManifest> ReadManifestAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return new SyncManifest(1, DateTimeOffset.MinValue, [], []);
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<SyncManifest>(stream, cancellationToken: cancellationToken)
            ?? new SyncManifest(1, DateTimeOffset.MinValue, [], []);
    }
}
