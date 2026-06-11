using WalkmanSync.Core;
using WalkmanSync.Infrastructure;

namespace WalkmanSync.Tests;

public sealed class TrackMatcherTests
{
    private readonly TrackMatcher _matcher = new();

    [Fact]
    public void MatchesExactIsrc()
    {
        var source = Spotify("Song", "Artist", "Album", 200_000, "ABC123");
        var file = Lidarr(1, "Different title", "Other", "Other", 1, "ABC123");

        var result = Assert.Single(_matcher.Match([source], [file]));

        Assert.Equal(MatchDisposition.Matched, result.Disposition);
        Assert.Equal(1, result.Score);
        Assert.Equal(1, result.File!.Id);
    }

    [Fact]
    public void MatchesNormalizedMetadataAndDuration()
    {
        var source = Spotify("Héroes - Remastered", "Beyoncé", "Great Album", 201_000);
        var file = Lidarr(2, "Heroes Remastered", "Beyonce", "Great Album", 202_000);

        var result = Assert.Single(_matcher.Match([source], [file]));

        Assert.Equal(MatchDisposition.Matched, result.Disposition);
        Assert.True(result.Score >= 0.78);
    }

    [Fact]
    public void MarksCloseCandidatesAmbiguous()
    {
        var source = Spotify("Song", "Artist", "Album", 200_000);
        var first = Lidarr(1, "Song", "Artist", "Album", 200_000);
        var second = Lidarr(2, "Song", "Artist", "Album", 200_000);

        var result = Assert.Single(_matcher.Match([source], [first, second]));

        Assert.Equal(MatchDisposition.Ambiguous, result.Disposition);
        Assert.NotEmpty(result.Alternatives);
    }

    [Fact]
    public void MarksUnrelatedTrackMissing()
    {
        var result = Assert.Single(_matcher.Match(
            [Spotify("Song", "Artist", "Album", 200_000)],
            [Lidarr(1, "Unrelated", "Someone", "Else", 30_000)]));

        Assert.Equal(MatchDisposition.Missing, result.Disposition);
    }

    private static SpotifyTrack Spotify(
        string title,
        string artist,
        string album,
        int duration,
        string? isrc = null) =>
        new("spotify", title, [artist], album, duration, isrc, 1, 1);

    private static LidarrTrackFile Lidarr(
        int id,
        string title,
        string artist,
        string album,
        int duration,
        string? isrc = null) =>
        new(id, 1, 1, $"/music/{id}.flac", 100, title, [artist], album, duration, isrc, "flac");
}
