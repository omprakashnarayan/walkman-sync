using WalkmanSync.Core;
using WalkmanSync.Infrastructure;

namespace WalkmanSync.Tests;

public sealed class SyncPlannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "walkmansync-tests", Guid.NewGuid().ToString("N"));

    public SyncPlannerTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void SplitsPlaylistsAtWalkmanLimit()
    {
        var tracks = Enumerable.Range(1, 1001)
            .Select(index => new SpotifyTrack(
                index.ToString(),
                $"Song {index}",
                ["Artist"],
                "Album",
                180_000,
                null,
                1,
                index))
            .ToArray();
        var matches = tracks.Select((track, index) => new TrackMatch(
            track,
            MatchDisposition.Matched,
            new LidarrTrackFile(
                index + 1,
                1,
                1,
                $"/music/{index + 1}.mp3",
                0,
                track.Title,
                track.Artists,
                track.Album,
                track.DurationMs,
                null,
                "mp3"),
            1,
            [],
            "test")).ToArray();

        var plan = new SyncPlanner().CreatePlan(
            _root,
            [new PlaylistSelection("id", "Large Playlist", tracks)],
            matches);

        Assert.Equal(2, plan.Playlists.Count);
        Assert.Equal(999, plan.Playlists[0].RelativeTrackPaths.Count);
        Assert.Equal(2, plan.Playlists[1].RelativeTrackPaths.Count);
    }

    [Fact]
    public void SanitizesDestinationNames()
    {
        var track = new SpotifyTrack("id", "Bad:Name?", ["Artist/Name"], "Album*Name", 1, null, 1, 1);
        var file = new LidarrTrackFile(1, 1, 1, "/music/a.flac", 0, track.Title, track.Artists, track.Album, 1, null, "flac");
        var plan = new SyncPlanner().CreatePlan(
            _root,
            [new PlaylistSelection("id", "List", [track])],
            [new TrackMatch(track, MatchDisposition.Matched, file, 1, [], "test")]);

        var relative = Assert.Single(plan.Items).RelativeDestination;
        Assert.DoesNotContain(':', relative);
        Assert.DoesNotContain('?', relative);
        Assert.DoesNotContain('*', relative);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }
}
