using WalkmanSync.Core;
using WalkmanSync.Infrastructure;

namespace WalkmanSync.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            PrintHelp();
            return 0;
        }

        var services = new AppServices();
        await services.Database.InitializeAsync();
        try
        {
            var settings = await services.Settings.LoadAsync();
            switch (args[0].ToLowerInvariant())
            {
                case "devices":
                    PrintDevices(services.Devices.FindStorages());
                    break;
                case "inspect":
                    await InspectAsync(services, args.Skip(1).FirstOrDefault());
                    break;
                case "connections":
                    await TestConnectionsAsync(services, settings);
                    break;
                case "match":
                    await MatchAsync(services, settings, printRows: true);
                    break;
                case "plan":
                    await PlanAsync(services, settings, RequireArgument(args, 1, "storage root"), execute: false, false);
                    break;
                case "sync":
                    await PlanAsync(
                        services,
                        settings,
                        RequireArgument(args, 1, "storage root"),
                        execute: true,
                        args.Contains("--prune", StringComparer.OrdinalIgnoreCase));
                    break;
                case "backup":
                    await BackupAsync(
                        services,
                        RequireArgument(args, 1, "storage root"),
                        RequireArgument(args, 2, "backup destination"));
                    break;
                case "logs":
                    foreach (var line in await services.Database.GetRecentEventsAsync(200))
                    {
                        Console.WriteLine(line);
                    }
                    break;
                default:
                    Console.Error.WriteLine($"Unknown command: {args[0]}");
                    PrintHelp();
                    return 2;
            }

            return 0;
        }
        catch (Exception exception)
        {
            await services.Database.RecordEventAsync("Error", "CLI", exception.ToString());
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            """
            Walkman Sync CLI

              devices                         List removable/Walkman-like storage
              inspect [storage-root]          Run read-only device inspection
              connections                     Test Lidarr and bridge
              match                           Match Spotify Liked Songs to Lidarr
              plan <storage-root>              Print a Liked Songs sync plan
              sync <storage-root> [--prune]   Execute USB sync
              backup <storage-root> <folder>  Create a verified full backup
              logs                            Print recent application events

            Connection settings and credentials are shared with the desktop app.
            """);
    }

    private static void PrintDevices(IReadOnlyList<WalkmanStorage> storages)
    {
        foreach (var storage in storages)
        {
            Console.WriteLine(
                $"{storage.RootPath}\t{storage.DisplayName}\t" +
                $"{storage.FreeBytes / 1_073_741_824d:N1} GiB free\t" +
                $"{(storage.IsLikelyWalkman ? "Walkman-like" : "removable")}");
        }
    }

    private static async Task InspectAsync(AppServices services, string? storageRoot)
    {
        var storages = services.Devices.FindStorages();
        var storage = string.IsNullOrWhiteSpace(storageRoot)
            ? storages.FirstOrDefault(item => item.IsLikelyWalkman) ?? storages.FirstOrDefault()
            : storages.FirstOrDefault(item =>
                string.Equals(
                    Path.GetFullPath(item.RootPath).TrimEnd('\\'),
                    Path.GetFullPath(storageRoot).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase));
        if (storage is null)
        {
            throw new InvalidOperationException("No matching Walkman storage was found.");
        }

        var identity = await services.Devices.InspectAsync(storage);
        Console.WriteLine($"Model: {identity.Model}");
        Console.WriteLine($"Serial: {identity.SerialNumber ?? "Unavailable"}");
        Console.WriteLine($"Product ID: {identity.ProductId ?? "Unavailable"}");
        Console.WriteLine($"Model ID: {(identity.ModelId is null ? "Unavailable" : $"0x{identity.ModelId:X8}")}");
        Console.WriteLine($"Destination: {identity.Destination?.ToString() ?? "Unavailable"}");
        Console.WriteLine($"Source: {identity.Source}");
        if (identity.Warning is not null)
        {
            Console.WriteLine($"Warning: {identity.Warning}");
        }
    }

    private static async Task TestConnectionsAsync(AppServices services, AppConnectionSettings settings)
    {
        var lidarr = services.CreateLidarr(settings);
        var bridge = services.CreateBridge(settings);
        var status = await lidarr.GetStatusAsync();
        var health = await bridge.GetHealthAsync();
        Console.WriteLine($"Lidarr: {status.InstanceName} {status.Version}");
        Console.WriteLine($"Bridge: {health.Status}; {health.LidarrStatus}");
    }

    private static async Task<(PlaylistSelection Selection, IReadOnlyList<TrackMatch> Matches)> MatchAsync(
        AppServices services,
        AppConnectionSettings settings,
        bool printRows)
    {
        var token = services.ReadSpotifyToken()
            ?? throw new InvalidOperationException("Connect Spotify in the desktop app first.");
        if (token.IsExpiring())
        {
            token = await services.Spotify.RefreshAsync(settings.SpotifyClientId, token);
            services.SaveSpotifyToken(token);
        }

        var tracks = await services.Spotify.GetSavedTracksAsync(token);
        var library = await services.CreateLidarr(settings).GetTrackFilesAsync();
        var matches = services.Matcher.Match(tracks, library).ToArray();
        if (printRows)
        {
            foreach (var match in matches)
            {
                Console.WriteLine(
                    $"{match.Disposition,-10} {match.Score:0.000} " +
                    $"{match.Source.PrimaryArtist} - {match.Source.Title} -> " +
                    $"{match.File?.Path ?? "(none)"}");
            }
        }

        Console.WriteLine(
            $"Matched: {matches.Count(match => match.Disposition == MatchDisposition.Matched)}, " +
            $"ambiguous: {matches.Count(match => match.Disposition == MatchDisposition.Ambiguous)}, " +
            $"missing: {matches.Count(match => match.Disposition == MatchDisposition.Missing)}");
        return (new PlaylistSelection("liked", "Liked Songs", tracks), matches);
    }

    private static async Task PlanAsync(
        AppServices services,
        AppConnectionSettings settings,
        string storageRoot,
        bool execute,
        bool prune)
    {
        var (selection, matches) = await MatchAsync(services, settings, printRows: false);
        var plan = services.Planner.CreatePlan(storageRoot, [selection], matches);
        Console.WriteLine(
            $"{plan.Items.Count} files; {plan.Playlists.Count} playlists; " +
            $"{plan.RequiredBytes / 1_048_576d:N1} MiB required; capacity: {plan.HasCapacity}");
        foreach (var warning in plan.Warnings)
        {
            Console.WriteLine("WARNING: " + warning);
        }

        if (!execute)
        {
            return;
        }

        var executor = new SyncExecutor(services.CreateBridge(settings));
        var progress = new Progress<SyncProgress>(value =>
            Console.WriteLine($"{value.Completed}/{value.Total} {value.Operation}"));
        var result = await executor.ExecuteAsync(plan, prune, progress);
        Console.WriteLine(
            $"Copied {result.Copied}; skipped {result.Skipped}; removed {result.Removed}; errors {result.Errors.Count}");
        foreach (var error in result.Errors)
        {
            Console.Error.WriteLine(error);
        }
    }

    private static async Task BackupAsync(AppServices services, string storageRoot, string destination)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(storageRoot))!);
        var storage = new WalkmanStorage(
            drive.Name,
            drive.VolumeLabel,
            Path.GetFullPath(storageRoot),
            drive.TotalSize,
            drive.AvailableFreeSpace,
            true,
            false);
        var result = await services.Backups.CreateAsync(
            storage,
            destination,
            new Progress<SyncProgress>(value =>
                Console.WriteLine($"{value.Completed}/{value.Total} files")));
        Console.WriteLine($"Backup: {result.Destination}");
        Console.WriteLine($"Manifest: {result.ManifestPath}");
    }

    private static string RequireArgument(string[] args, int index, string name) =>
        args.Length > index && !string.IsNullOrWhiteSpace(args[index])
            ? args[index]
            : throw new ArgumentException($"Missing {name}.");
}
