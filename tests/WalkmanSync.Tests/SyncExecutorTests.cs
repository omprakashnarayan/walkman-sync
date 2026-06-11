using WalkmanSync.Core;
using WalkmanSync.Infrastructure;

namespace WalkmanSync.Tests;

public sealed class SyncExecutorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "walkmansync-tests", Guid.NewGuid().ToString("N"));

    public SyncExecutorTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task ResumesPartialCopyAndWritesManifest()
    {
        var bytes = Enumerable.Range(0, 2000).Select(index => (byte)(index % 251)).ToArray();
        var relative = Path.Combine("MUSIC", "Spotify Sync", "Artist", "Album", "Song.flac");
        var partial = Path.Combine(_root, relative) + ".partial";
        Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
        await File.WriteAllBytesAsync(partial, bytes[..500]);
        var plan = new SyncPlan(
            _root,
            [new SyncItem(10, "Song.flac", relative, bytes.Length, ["Liked Songs"])],
            [new PlaylistPlan("Liked Songs", ["Spotify Sync/Artist/Album/Song.flac"])],
            bytes.Length,
            long.MaxValue,
            []);

        var bridge = new FakeBridgeClient(bytes);
        var result = await new SyncExecutor(bridge).ExecuteAsync(plan, false);

        Assert.Equal(1, result.Copied);
        Assert.Equal(500, bridge.LastOffset);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(_root, relative)));
        Assert.True(File.Exists(Path.Combine(_root, ".walkman-sync", "manifest.json")));
        Assert.True(File.Exists(Path.Combine(_root, "MUSIC", "Liked Songs.m3u")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private sealed class FakeBridgeClient(byte[] bytes) : IBridgeClient
    {
        public long LastOffset { get; private set; }

        public Task<BridgeHealth> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BridgeHealth("ok", "ok", DateTimeOffset.UtcNow));

        public Task<Stream> OpenFileAsync(
            int trackFileId,
            long offset = 0,
            CancellationToken cancellationToken = default)
        {
            LastOffset = offset;
            return Task.FromResult<Stream>(new MemoryStream(bytes[(int)offset..], writable: false));
        }
    }
}
