using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WalkmanSync.Core;
using WalkmanSync.Infrastructure;

namespace WalkmanSync.App;

public partial class MainWindow : Window
{
    private readonly AppServices _services = new();
    private readonly ObservableCollection<MatchRow> _matchRows = [];
    private AppConnectionSettings _settings = new();
    private SpotifyToken? _spotifyToken;
    private IReadOnlyList<SpotifyPlaylist> _spotifyPlaylists = [];
    private IReadOnlyList<LidarrTrackFile> _library = [];
    private readonly List<PlaylistSelection> _selections = [];
    private SyncPlan? _syncPlan;
    private DeviceIdentity? _deviceIdentity;
    private FirmwarePackageInfo? _firmwarePackage;
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        MatchesGrid.ItemsSource = _matchRows;
        BackupDestinationText.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "Walkman Backups");
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await RunGuardAsync("Initializing", async () =>
        {
            await _services.Database.InitializeAsync();
            _settings = await _services.Settings.LoadAsync();
            SpotifyClientIdText.Text = _settings.SpotifyClientId;
            LidarrUrlText.Text = _settings.LidarrUrl;
            BridgeUrlText.Text = _settings.BridgeUrl;
            PruneManagedCheck.IsChecked = _settings.PruneManagedFiles;
            _spotifyToken = _services.ReadSpotifyToken();
            SpotifySummaryText.Text = _spotifyToken is null
                ? "Not connected"
                : "Authorization token saved in Windows Credential Manager.";
            await RefreshStorageCoreAsync();
            await RefreshLogsCoreAsync();
        });
    }

    private async void SaveConnections_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Saving connections", SaveConnectionsCoreAsync);

    private async Task SaveConnectionsCoreAsync()
    {
        _settings = new AppConnectionSettings
        {
            SpotifyClientId = SpotifyClientIdText.Text.Trim(),
            LidarrUrl = LidarrUrlText.Text.Trim(),
            BridgeUrl = BridgeUrlText.Text.Trim(),
            PreferredStorageRoot = (StorageCombo.SelectedItem as WalkmanStorage)?.RootPath
                ?? _settings.PreferredStorageRoot,
            PruneManagedFiles = PruneManagedCheck.IsChecked == true
        };
        if (!string.IsNullOrWhiteSpace(LidarrApiKeyText.Password))
        {
            _services.Credentials.Save(AppServices.LidarrApiKeyCredential, LidarrApiKeyText.Password);
            LidarrApiKeyText.Clear();
        }

        if (!string.IsNullOrWhiteSpace(BridgeTokenText.Password))
        {
            _services.Credentials.Save(AppServices.BridgeTokenCredential, BridgeTokenText.Password);
            BridgeTokenText.Clear();
        }

        await _services.Settings.SaveAsync(_settings);
        await LogAsync("Information", "Settings", "Connection settings saved.");
        GlobalStatusText.Text = "Settings saved.";
    }

    private async void ConnectSpotify_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Connecting Spotify", async () =>
        {
            await SaveConnectionsCoreAsync();
            _spotifyToken = await _services.Spotify.AuthenticateAsync(_settings.SpotifyClientId);
            _services.SaveSpotifyToken(_spotifyToken);
            SpotifyStatusText.Text = "Spotify connected. The refresh token is stored in Windows Credential Manager.";
            SpotifySummaryText.Text = "Connected";
            await LogAsync("Information", "Spotify", "OAuth authorization completed.");
        });

    private async void LoadLikedSongs_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Loading liked songs", async () =>
        {
            var token = await EnsureSpotifyTokenAsync();
            var tracks = await _services.Spotify.GetSavedTracksAsync(token);
            _selections.RemoveAll(item => item.Id == "liked");
            _selections.Insert(0, new PlaylistSelection("liked", "Liked Songs", tracks));
            SpotifyStatusText.Text = $"Loaded {tracks.Count:N0} liked songs.";
            SpotifySummaryText.Text = $"{tracks.Count:N0} liked songs loaded";
            await LogAsync("Information", "Spotify", $"Loaded {tracks.Count} liked songs.");
        });

    private async void LoadPlaylists_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Loading Spotify playlists", async () =>
        {
            var token = await EnsureSpotifyTokenAsync();
            _spotifyPlaylists = await _services.Spotify.GetPlaylistsAsync(token);
            SpotifyPlaylistsList.ItemsSource = _spotifyPlaylists;
            SpotifyStatusText.Text = $"Loaded {_spotifyPlaylists.Count:N0} playlists. Select the ones to sync.";
        });

    private async void LoadSelectedPlaylists_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Loading selected playlists", async () =>
        {
            var selected = SpotifyPlaylistsList.SelectedItems.Cast<SpotifyPlaylist>().ToArray();
            if (selected.Length == 0)
            {
                throw new InvalidOperationException("Select at least one Spotify playlist.");
            }

            var token = await EnsureSpotifyTokenAsync();
            foreach (var playlist in selected)
            {
                var tracks = await _services.Spotify.GetPlaylistTracksAsync(token, playlist.Id);
                _selections.RemoveAll(item => item.Id == playlist.Id);
                _selections.Add(new PlaylistSelection(playlist.Id, playlist.Name, tracks));
            }

            SpotifyStatusText.Text = $"Ready to sync {_selections.Count} source lists.";
            await LogAsync("Information", "Spotify", $"Loaded {selected.Length} selected playlists.");
        });

    private async void TestConnections_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Testing connections", async () =>
        {
            await SaveConnectionsCoreAsync();
            var lidarr = _services.CreateLidarr(_settings);
            var bridge = _services.CreateBridge(_settings);
            var status = await lidarr.GetStatusAsync();
            var health = await bridge.GetHealthAsync();
            LidarrStatusText.Text =
                $"Lidarr {status.Version} ({status.InstanceName}); bridge {health.Status}, {health.LidarrStatus}.";
            LidarrSummaryText.Text = LidarrStatusText.Text;
            await LogAsync("Information", "Connections", LidarrStatusText.Text);
        });

    private async void ScanLibrary_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Scanning Lidarr", ScanLibraryCoreAsync);

    private async Task ScanLibraryCoreAsync()
    {
        await SaveConnectionsCoreAsync();
        _library = await _services.CreateLidarr(_settings).GetTrackFilesAsync();
        LidarrStatusText.Text = $"Indexed {_library.Count:N0} Lidarr track files.";
        LidarrSummaryText.Text = LidarrStatusText.Text;
        await LogAsync("Information", "Lidarr", $"Indexed {_library.Count} track files.");
    }

    private async void RunMatching_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Matching tracks", async () =>
        {
            if (_selections.Count == 0)
            {
                throw new InvalidOperationException("Load Liked Songs or at least one Spotify playlist first.");
            }

            if (_library.Count == 0)
            {
                await ScanLibraryCoreAsync();
            }

            var sourceTracks = _selections
                .SelectMany(selection => selection.Tracks)
                .GroupBy(track => track.SpotifyId)
                .Select(group => group.First())
                .ToArray();
            var matches = _services.Matcher.Match(sourceTracks, _library).ToArray();
            _matchRows.Clear();
            foreach (var match in matches)
            {
                var manualFileId = await _services.Database.GetManualMatchAsync(match.Source.SpotifyId);
                var manualFile = manualFileId is null
                    ? null
                    : _library.FirstOrDefault(file => file.Id == manualFileId);
                var effective = manualFile is null
                    ? match
                    : match with
                    {
                        Disposition = MatchDisposition.ManuallySelected,
                        File = manualFile,
                        Score = 1,
                        Reason = "Saved manual selection."
                    };
                _matchRows.Add(new MatchRow(effective));
            }

            var approved = _matchRows.Count(row =>
                row.Match.Disposition is MatchDisposition.Matched or MatchDisposition.ManuallySelected);
            var ambiguous = _matchRows.Count(row => row.Match.Disposition == MatchDisposition.Ambiguous);
            var missing = _matchRows.Count(row => row.Match.Disposition == MatchDisposition.Missing);
            GlobalStatusText.Text = $"Matching complete: {approved} approved, {ambiguous} ambiguous, {missing} missing.";
            await LogAsync("Information", "Matching", GlobalStatusText.Text);
        });

    private async void ApproveMatch_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Approving match", async () =>
        {
            if (MatchesGrid.SelectedItem is not MatchRow row || row.Match.File is null)
            {
                throw new InvalidOperationException("Select an ambiguous row with a proposed Lidarr file.");
            }

            row.Update(row.Match with
            {
                Disposition = MatchDisposition.ManuallySelected,
                Score = 1,
                Reason = "Approved manually."
            });
            await _services.Database.SaveManualMatchAsync(row.Match.Source.SpotifyId, row.Match.File.Id);
            await LogAsync("Information", "Matching", $"Approved {row.SourceDisplay} -> file {row.Match.File.Id}.");
        });

    private async void QueueMissingAlbum_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Reviewing missing album", async () =>
        {
            if (MatchesGrid.SelectedItem is not MatchRow row)
            {
                throw new InvalidOperationException("Select a missing or ambiguous Spotify track.");
            }

            if (!int.TryParse(QualityProfileIdText.Text, out var qualityProfileId) || qualityProfileId <= 0)
            {
                throw new InvalidOperationException("Enter a valid Lidarr quality profile ID.");
            }

            var rootFolder = LidarrRootFolderText.Text.Trim();
            if (string.IsNullOrWhiteSpace(rootFolder))
            {
                throw new InvalidOperationException("Enter the Lidarr root folder path as Lidarr sees it.");
            }

            var lidarr = _services.CreateLidarr(_settings);
            var query = $"{row.Match.Source.PrimaryArtist} {row.Match.Source.Album}";
            var candidates = await lidarr.LookupAlbumsAsync(query);
            var candidate = candidates
                .OrderByDescending(item =>
                    TrackMatcher.Normalize(item.Title) == TrackMatcher.Normalize(row.Match.Source.Album))
                .ThenByDescending(item =>
                    TrackMatcher.Normalize(item.Artist) == TrackMatcher.Normalize(row.Match.Source.PrimaryArtist))
                .FirstOrDefault()
                ?? throw new InvalidOperationException("Lidarr returned no album candidate.");

            var confirmation = MessageBox.Show(
                $"Queue this album in Lidarr?\n\n{candidate.Artist} - {candidate.Title}\n\n" +
                "Lidarr is album-oriented and may download the entire album.",
                "Confirm Lidarr album search",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes)
            {
                return;
            }

            var albumId = await lidarr.AddAlbumAsync(candidate, qualityProfileId, rootFolder);
            await lidarr.QueueAlbumSearchAsync(albumId);
            await LogAsync("Information", "Lidarr", $"Queued album {candidate.Artist} - {candidate.Title}.");
            MessageBox.Show("Album search queued in Lidarr.", "Walkman Sync");
        });

    private async void RefreshStorage_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Refreshing storage", RefreshStorageCoreAsync);

    private Task RefreshStorageCoreAsync()
    {
        var storages = _services.Devices.FindStorages();
        StorageCombo.ItemsSource = storages;
        StorageCombo.SelectedItem = storages.FirstOrDefault(storage =>
            string.Equals(storage.RootPath, _settings.PreferredStorageRoot, StringComparison.OrdinalIgnoreCase))
            ?? storages.FirstOrDefault(storage => storage.IsLikelyWalkman)
            ?? storages.FirstOrDefault();
        DeviceSummaryText.Text = storages.Count == 0
            ? "No removable or Walkman-like storage detected."
            : $"Detected {storages.Count} storage volume(s).";
        return Task.CompletedTask;
    }

    private async void StorageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StorageCombo.SelectedItem is WalkmanStorage storage)
        {
            DeviceSummaryText.Text =
                $"{storage.DisplayName}: {storage.FreeBytes / 1_073_741_824d:N1} GiB free";
            _settings = _settings with { PreferredStorageRoot = storage.RootPath };
            if (!_busy)
            {
                await _services.Settings.SaveAsync(_settings);
            }
        }
    }

    private async void BuildPlan_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Building sync plan", BuildPlanCoreAsync);

    private Task BuildPlanCoreAsync()
    {
        if (StorageCombo.SelectedItem is not WalkmanStorage storage)
        {
            throw new InvalidOperationException("Connect and select the Walkman internal storage or SD card.");
        }

        if (_matchRows.Count == 0)
        {
            throw new InvalidOperationException("Run track matching first.");
        }

        _syncPlan = _services.Planner.CreatePlan(
            storage.RootPath,
            _selections,
            _matchRows.Select(row => row.Match).ToArray());
        SyncPlanGrid.ItemsSource = _syncPlan.Items;
        SyncPlanSummaryText.Text =
            $"{_syncPlan.Items.Count:N0} unique files, {_syncPlan.Playlists.Count:N0} playlist files, " +
            $"{_syncPlan.RequiredBytes / 1_048_576d:N1} MiB to copy, " +
            $"{_syncPlan.AvailableBytes / 1_073_741_824d:N1} GiB free. " +
            string.Join(" ", _syncPlan.Warnings.Take(5));
        return Task.CompletedTask;
    }

    private async void ExecuteSync_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Synchronizing Walkman", async () =>
        {
            if (_syncPlan is null)
            {
                await BuildPlanCoreAsync();
            }

            var bridge = _services.CreateBridge(_settings);
            var executor = new SyncExecutor(bridge);
            var progress = new Progress<SyncProgress>(value =>
            {
                SyncProgressText.Text =
                    $"{value.Operation} ({value.Completed}/{Math.Max(value.Total, 1)})";
                SyncProgressBar.Value = value.TotalBytes > 0
                    ? Math.Clamp(value.BytesCopied * 100d / value.TotalBytes, 0, 100)
                    : value.Total > 0
                        ? value.Completed * 100d / value.Total
                        : 0;
            });
            var result = await executor.ExecuteAsync(
                _syncPlan!,
                PruneManagedCheck.IsChecked == true,
                progress);
            SyncProgressBar.Value = 100;
            SyncProgressText.Text =
                $"Complete: {result.Copied} copied, {result.Skipped} unchanged, " +
                $"{result.Removed} removed, {result.Errors.Count} errors.";
            await LogAsync(
                result.Errors.Count == 0 ? "Information" : "Warning",
                "Sync",
                SyncProgressText.Text);
            if (result.Errors.Count > 0)
            {
                MessageBox.Show(string.Join(Environment.NewLine, result.Errors.Take(20)), "Sync completed with errors");
            }
        });

    private async void Backup_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Backing up Walkman", async () =>
        {
            if (StorageCombo.SelectedItem is not WalkmanStorage storage)
            {
                throw new InvalidOperationException("Select a Walkman storage volume.");
            }

            var destination = BackupDestinationText.Text.Trim();
            Directory.CreateDirectory(destination);
            var progress = new Progress<SyncProgress>(value =>
            {
                BackupStatusText.Text = $"{value.Operation}: {value.Completed}/{value.Total} files";
            });
            var result = await _services.Backups.CreateAsync(storage, destination, progress);
            BackupStatusText.Text =
                $"Backup complete: {result.FileCount:N0} files, {result.TotalBytes / 1_048_576d:N1} MiB\n{result.Destination}";
            FirmwareBackupConfirmedCheck.IsChecked = true;
            await LogAsync("Information", "Backup", BackupStatusText.Text);
        });

    private async void InspectDevice_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Inspecting device", async () =>
        {
            if (StorageCombo.SelectedItem is not WalkmanStorage storage)
            {
                throw new InvalidOperationException("Select a Walkman storage volume.");
            }

            _deviceIdentity = await _services.Devices.InspectAsync(storage);
            DeviceInfoText.Text =
                $"Model: {_deviceIdentity.Model}\n" +
                $"Serial: {_deviceIdentity.SerialNumber ?? "Unavailable"}\n" +
                $"Product ID: {_deviceIdentity.ProductId ?? "Unavailable"}\n" +
                $"Model ID: {(_deviceIdentity.ModelId is null ? "Unavailable" : $"0x{_deviceIdentity.ModelId:X8}")}\n" +
                $"Destination: {_deviceIdentity.Destination?.ToString() ?? "Unavailable"}\n" +
                $"Update filename: {_deviceIdentity.FirmwareUpdateName ?? "Unavailable"}\n" +
                $"Source: {_deviceIdentity.Source}\n" +
                $"Warning: {_deviceIdentity.Warning ?? "None"}";
            await LogAsync("Information", "Device", $"Inspected {storage.DisplayName} using {_deviceIdentity.Source}.");
        });

    private void BrowseFirmware_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Windows updater (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            FirmwarePathText.Text = dialog.FileName;
        }
    }

    private async void InspectFirmware_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Inspecting firmware package", InspectFirmwareCoreAsync);

    private async Task InspectFirmwareCoreAsync()
    {
        _firmwarePackage = await _services.Firmware.InspectPackageAsync(FirmwarePathText.Text.Trim());
        FirmwareInfoText.Text =
            $"File: {Path.GetFileName(_firmwarePackage.Path)}\n" +
            $"SHA-256: {_firmwarePackage.Sha256}\n" +
            $"Size: {_firmwarePackage.Size:N0} bytes\n" +
            $"Status: {_firmwarePackage.ValidationMessage}";
    }

    private async void TrustFirmware_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Trusting firmware checksum", async () =>
        {
            if (_firmwarePackage is null ||
                !string.Equals(_firmwarePackage.Path, FirmwarePathText.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                await InspectFirmwareCoreAsync();
            }

            var confirmation = MessageBox.Show(
                $"Trust only this exact SHA-256 checksum?\n\n{_firmwarePackage!.Sha256}\n\n" +
                "Only do this after verifying the updater came from Sony or the matching MrWalkman release.",
                "Trust firmware checksum",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes)
            {
                return;
            }

            await _services.Firmware.TrustPackageAsync(_firmwarePackage, Path.GetFileName(_firmwarePackage.Path));
            await InspectFirmwareCoreAsync();
            await LogAsync("Warning", "Firmware", $"Trusted checksum {_firmwarePackage!.Sha256}.");
        });

    private async void LaunchFirmware_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Launching updater", async () =>
        {
            await InspectFirmwareCoreAsync();
            if (_deviceIdentity is null)
            {
                if (StorageCombo.SelectedItem is not WalkmanStorage storage)
                {
                    throw new InvalidOperationException("Select and inspect the connected Walkman first.");
                }
                _deviceIdentity = await _services.Devices.InspectAsync(storage);
            }

            await _services.Firmware.LaunchAsync(
                _firmwarePackage!,
                _deviceIdentity,
                FirmwareBackupConfirmedCheck.IsChecked == true,
                StockRevertConfirmedCheck.IsChecked == true);
            await LogAsync("Warning", "Firmware", $"Launched trusted updater {Path.GetFileName(_firmwarePackage!.Path)}.");
        });

    private async void RefreshLogs_Click(object sender, RoutedEventArgs e) =>
        await RunGuardAsync("Refreshing logs", RefreshLogsCoreAsync);

    private async Task RefreshLogsCoreAsync()
    {
        LogsText.Text = string.Join(Environment.NewLine, await _services.Database.GetRecentEventsAsync(500));
    }

    private async Task<SpotifyToken> EnsureSpotifyTokenAsync()
    {
        _spotifyToken ??= _services.ReadSpotifyToken();
        if (_spotifyToken is null)
        {
            throw new InvalidOperationException("Connect Spotify first.");
        }

        if (_spotifyToken.IsExpiring())
        {
            _spotifyToken = await _services.Spotify.RefreshAsync(_settings.SpotifyClientId, _spotifyToken);
            _services.SaveSpotifyToken(_spotifyToken);
        }

        return _spotifyToken;
    }

    private Task LogAsync(string level, string category, string message) =>
        _services.Database.RecordEventAsync(level, category, message.ReplaceLineEndings(" "));

    private async Task RunGuardAsync(string operation, Func<Task> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        GlobalStatusText.Text = operation + "...";
        try
        {
            await action();
            if (GlobalStatusText.Text.EndsWith("...", StringComparison.Ordinal))
            {
                GlobalStatusText.Text = operation + " complete.";
            }
        }
        catch (OperationCanceledException)
        {
            GlobalStatusText.Text = operation + " cancelled.";
        }
        catch (Exception exception)
        {
            GlobalStatusText.Text = operation + " failed: " + exception.Message;
            try
            {
                await LogAsync("Error", operation, exception.ToString());
            }
            catch
            {
                // Preserve the original error if persistence is unavailable.
            }
            MessageBox.Show(exception.Message, "Walkman Sync", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
        }
    }

    private sealed class MatchRow : INotifyPropertyChanged
    {
        public MatchRow(TrackMatch match) => Match = match;

        public TrackMatch Match { get; private set; }
        public string SourceDisplay => $"{Match.Source.PrimaryArtist} - {Match.Source.Title}";
        public MatchDisposition Disposition => Match.Disposition;
        public string MatchDisplay => Match.File is null
            ? ""
            : $"{string.Join(", ", Match.File.Artists)} - {Match.File.Title}";
        public string ScoreDisplay => Match.Score.ToString("0.000");
        public string Reason => Match.Reason;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Update(TrackMatch match)
        {
            Match = match;
            OnPropertyChanged(nameof(Disposition));
            OnPropertyChanged(nameof(MatchDisplay));
            OnPropertyChanged(nameof(ScoreDisplay));
            OnPropertyChanged(nameof(Reason));
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
