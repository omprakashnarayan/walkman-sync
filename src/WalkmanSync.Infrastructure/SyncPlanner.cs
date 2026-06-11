using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class SyncPlanner : ISyncPlanner
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "flac", "wav", "aac", "m4a", "alac", "aiff", "aif", "ape", "dsf", "dff", "ogg", "wma"
    };

    public SyncPlan CreatePlan(
        string storageRoot,
        IReadOnlyList<PlaylistSelection> playlists,
        IReadOnlyList<TrackMatch> matches)
    {
        if (!Directory.Exists(storageRoot))
        {
            throw new DirectoryNotFoundException($"Storage root was not found: {storageRoot}");
        }

        var matchBySpotifyId = matches
            .Where(match =>
                match.File is not null &&
                match.Disposition is MatchDisposition.Matched or MatchDisposition.ManuallySelected)
            .GroupBy(match => match.Source.SpotifyId)
            .ToDictionary(group => group.Key, group => group.First());
        var warnings = new List<string>();
        var sources = new List<SyncSource>();

        foreach (var playlist in playlists)
        {
            for (var index = 0; index < playlist.Tracks.Count; index++)
            {
                var track = playlist.Tracks[index];
                if (!matchBySpotifyId.TryGetValue(track.SpotifyId, out var match) || match.File is null)
                {
                    warnings.Add($"{playlist.Name}: no approved match for {track.PrimaryArtist} - {track.Title}");
                    continue;
                }

                if (!SupportedExtensions.Contains(match.File.Extension))
                {
                    warnings.Add($"{playlist.Name}: unsupported .{match.File.Extension} file for {track.Title}");
                    continue;
                }

                sources.Add(new SyncSource(playlist.Name, index, track, match.File));
            }
        }

        var initialItems = sources
            .GroupBy(source => source.File.Id)
            .Select(group =>
            {
                var source = group.First();
                var extension = string.IsNullOrWhiteSpace(source.File.Extension) ? "bin" : source.File.Extension;
                var trackPrefix = source.Track.TrackNumber > 0 ? $"{source.Track.TrackNumber:00} - " : "";
                var relative = Path.Combine(
                    "MUSIC",
                    "Spotify Sync",
                    PathSafety.SafeSegment(source.Track.PrimaryArtist),
                    PathSafety.SafeSegment(source.Track.Album),
                    PathSafety.SafeSegment($"{trackPrefix}{source.Track.Title}.{extension}", 160));
                return new SyncItem(
                    source.File.Id,
                    Path.GetFileName(source.File.Path),
                    relative,
                    source.File.Size,
                    group.Select(item => item.PlaylistName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            })
            .OrderBy(item => item.RelativeDestination, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var collisions = initialItems
            .GroupBy(item => item.RelativeDestination, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group)
            .Select(item => item.TrackFileId)
            .ToHashSet();
        var items = initialItems.Select(item =>
        {
            if (!collisions.Contains(item.TrackFileId))
            {
                return item;
            }

            var extension = Path.GetExtension(item.RelativeDestination);
            var withoutExtension = item.RelativeDestination[..^extension.Length];
            return item with { RelativeDestination = $"{withoutExtension} [{item.TrackFileId}]{extension}" };
        }).ToArray();

        var itemByFile = items.ToDictionary(item => item.TrackFileId);
        var playlistPlans = new List<PlaylistPlan>();
        foreach (var playlist in playlists)
        {
            var paths = sources
                .Where(source => string.Equals(source.PlaylistName, playlist.Name, StringComparison.Ordinal))
                .OrderBy(source => source.PlaylistIndex)
                .Select(source => itemByFile[source.File.Id].RelativeDestination)
                .Select(relative => Path.GetRelativePath("MUSIC", relative).Replace('\\', '/'))
                .ToArray();

            for (var start = 0; start < paths.Length; start += 999)
            {
                var part = paths.Skip(start).Take(999).ToArray();
                var suffix = paths.Length > 999 ? $" (Part {(start / 999) + 1})" : "";
                playlistPlans.Add(new PlaylistPlan(playlist.Name + suffix, part));
            }
        }

        var required = items.Sum(item =>
        {
            var destination = PathSafety.CombineUnderRoot(storageRoot, item.RelativeDestination);
            return File.Exists(destination) && new FileInfo(destination).Length == item.Size ? 0 : item.Size;
        });
        var available = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(storageRoot))!).AvailableFreeSpace;
        if (required > available)
        {
            warnings.Add($"Insufficient free space: need {required:N0} bytes, have {available:N0} bytes.");
        }

        return new SyncPlan(storageRoot, items, playlistPlans, required, available, warnings.Distinct().ToArray());
    }
}
