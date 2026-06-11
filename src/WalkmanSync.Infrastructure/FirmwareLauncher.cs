using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class FirmwareLauncher : IFirmwareLauncher
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<FirmwarePackageInfo> InspectPackageAsync(
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(packagePath))
        {
            throw new FileNotFoundException("Firmware updater package was not found.", packagePath);
        }

        await using var stream = new FileStream(
            packagePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 128,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
        var allowlist = await ReadAllowlistAsync(cancellationToken);
        var executable = string.Equals(Path.GetExtension(packagePath), ".exe", StringComparison.OrdinalIgnoreCase);
        var recognized = executable && allowlist.ContainsKey(hash);
        var message = !executable
            ? "Only Windows .exe updater packages can be launched."
            : recognized
                ? $"Trusted package: {allowlist[hash]}"
                : "Checksum is not trusted. Review the source and add it to the local allowlist before launch.";
        return new FirmwarePackageInfo(
            packagePath,
            hash,
            stream.Length,
            executable,
            recognized,
            message);
    }

    public async Task TrustPackageAsync(
        FirmwarePackageInfo package,
        string description,
        CancellationToken cancellationToken = default)
    {
        if (!package.IsExecutable)
        {
            throw new InvalidOperationException("Only executable updater packages can be trusted.");
        }

        var allowlist = await ReadAllowlistAsync(cancellationToken);
        allowlist[package.Sha256] = string.IsNullOrWhiteSpace(description)
            ? Path.GetFileName(package.Path)
            : description.Trim();
        AppPaths.EnsureCreated();
        var temporary = AppPaths.FirmwareAllowlistFile + ".tmp";
        await File.WriteAllTextAsync(
            temporary,
            JsonSerializer.Serialize(allowlist, JsonOptions),
            cancellationToken);
        File.Move(temporary, AppPaths.FirmwareAllowlistFile, true);
    }

    public Task LaunchAsync(
        FirmwarePackageInfo package,
        DeviceIdentity identity,
        bool backupConfirmed,
        bool stockRevertConfirmed,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!package.IsRecognized)
        {
            throw new InvalidOperationException("Firmware package checksum is not on the local trusted allowlist.");
        }

        if (!backupConfirmed)
        {
            throw new InvalidOperationException("A current backup must be confirmed before launching firmware tools.");
        }

        if (!stockRevertConfirmed)
        {
            throw new InvalidOperationException(
                "The installed A50 firmware port requires its matching StockRevert procedure before incompatible updates.");
        }

        if (!File.Exists(package.Path))
        {
            throw new FileNotFoundException("Firmware package disappeared before launch.", package.Path);
        }

        Process.Start(new ProcessStartInfo(package.Path)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(package.Path)
        });
        return Task.CompletedTask;
    }

    private static async Task<Dictionary<string, string>> ReadAllowlistAsync(
        CancellationToken cancellationToken)
    {
        AppPaths.EnsureCreated();
        if (!File.Exists(AppPaths.FirmwareAllowlistFile))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        await using var stream = File.OpenRead(AppPaths.FirmwareAllowlistFile);
        var values = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(
            stream,
            cancellationToken: cancellationToken);
        return new Dictionary<string, string>(
            values ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase);
    }
}
