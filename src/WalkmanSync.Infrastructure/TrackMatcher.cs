using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed partial class TrackMatcher : ITrackMatcher
{
    public IReadOnlyList<TrackMatch> Match(
        IReadOnlyList<SpotifyTrack> source,
        IReadOnlyList<LidarrTrackFile> library)
    {
        return source.Select(track => MatchOne(track, library)).ToArray();
    }

    private static TrackMatch MatchOne(SpotifyTrack source, IReadOnlyList<LidarrTrackFile> library)
    {
        var candidates = library
            .Select(file => (File: file, Score: Score(source, file)))
            .Where(candidate => candidate.Score >= 0.45)
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.File.Id)
            .Take(6)
            .ToArray();

        if (candidates.Length == 0)
        {
            return new TrackMatch(source, MatchDisposition.Missing, null, 0, [], "No credible library match.");
        }

        var best = candidates[0];
        var alternatives = candidates.Skip(1).Select(candidate => candidate.File).ToArray();
        var closeSecond = candidates.Length > 1 && best.Score - candidates[1].Score < 0.05;
        if (best.Score >= 0.78 && !closeSecond)
        {
            return new TrackMatch(
                source,
                MatchDisposition.Matched,
                best.File,
                best.Score,
                alternatives,
                best.Score >= 0.99 ? "Exact ISRC match." : "Metadata and duration match.");
        }

        return new TrackMatch(
            source,
            MatchDisposition.Ambiguous,
            best.File,
            best.Score,
            alternatives,
            closeSecond ? "Multiple files have nearly equal scores." : "Best match needs review.");
    }

    private static double Score(SpotifyTrack source, LidarrTrackFile candidate)
    {
        if (!string.IsNullOrWhiteSpace(source.Isrc) &&
            !string.IsNullOrWhiteSpace(candidate.Isrc) &&
            string.Equals(source.Isrc, candidate.Isrc, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        var title = Similarity(Normalize(source.Title), Normalize(candidate.Title));
        var artist = source.Artists.Count == 0
            ? 0
            : source.Artists.Max(sourceArtist =>
                candidate.Artists.Count == 0
                    ? 0
                    : candidate.Artists.Max(candidateArtist =>
                        Similarity(Normalize(sourceArtist), Normalize(candidateArtist))));
        var album = Similarity(Normalize(source.Album), Normalize(candidate.Album));
        var durationDifference = Math.Abs(source.DurationMs - candidate.DurationMs);
        var duration = source.DurationMs <= 0 || candidate.DurationMs <= 0
            ? 0.5
            : durationDifference <= 2000
                ? 1
                : durationDifference <= 5000
                    ? 0.7
                    : durationDifference <= 10000
                        ? 0.3
                        : 0;

        return (title * 0.42) + (artist * 0.35) + (album * 0.12) + (duration * 0.11);
    }

    public static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return WhitespaceRegex().Replace(NonWordRegex().Replace(builder.ToString(), " "), " ").Trim();
    }

    private static double Similarity(string left, string right)
    {
        if (left == right)
        {
            return 1;
        }

        if (left.Length == 0 || right.Length == 0)
        {
            return 0;
        }

        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var current = new int[right.Length + 1];
        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return 1d - ((double)previous[right.Length] / Math.Max(left.Length, right.Length));
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonWordRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
