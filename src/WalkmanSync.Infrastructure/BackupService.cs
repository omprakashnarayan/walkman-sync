using System.Security.Cryptography;
using System.Text.Json;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class BackupService : IBackupService
{
    public async Task<BackupResult> CreateAsync(
        WalkmanStorage storage,
        string destinationRoot,
        IProgress<SyncProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(storage.RootPath))
        {
            throw new DirectoryNotFoundException(storage.RootPath);
        }

        var destination = Path.Combine(
            destinationRoot,
            $"Walkman-{DateTimeOffset.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(destination);
        var files = EnumerateFilesSafe(storage.RootPath).ToArray();
        var entries = new List<object>();
        long copied = 0;

        for (var index = 0; index < files.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = files[index];
            var relative = Path.GetRelativePath(storage.RootPath, source);
            var target = PathSafety.CombineUnderRoot(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using var output = new FileStream(
                target,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                1024 * 128,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await input.CopyToAsync(output, cancellationToken);
            await output.FlushAsync(cancellationToken);
            await using var hashStream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(hashStream, cancellationToken));
            var size = new FileInfo(target).Length;
            copied += size;
            entries.Add(new { path = relative.Replace('\\', '/'), size, sha256 = hash });
            progress?.Report(new SyncProgress("Backing up", index + 1, files.Length, copied, 0));
        }

        var manifestPath = Path.Combine(destination, "backup-manifest.json");
        await File.WriteAllTextAsync(
            manifestPath,
            JsonSerializer.Serialize(
                new
                {
                    createdAt = DateTimeOffset.UtcNow,
                    storage.DisplayName,
                    storage.RootPath,
                    files = entries
                },
                new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);
        return new BackupResult(destination, files.Length, copied, manifestPath);
    }

    private static IEnumerable<string> EnumerateFilesSafe(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            string[] files;
            string[] directories;
            try
            {
                files = Directory.GetFiles(directory);
                directories = Directory.GetDirectories(directory);
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }

            foreach (var child in directories)
            {
                if (!string.Equals(Path.GetFileName(child), "System Volume Information", StringComparison.OrdinalIgnoreCase))
                {
                    pending.Push(child);
                }
            }
        }
    }
}
