using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Services
    .AddOptions<BridgeOptions>()
    .Bind(builder.Configuration.GetSection("Bridge"))
    .Validate(options => Uri.TryCreate(options.LidarrBaseUrl, UriKind.Absolute, out _), "LidarrBaseUrl is invalid.")
    .Validate(options => !string.IsNullOrWhiteSpace(options.LidarrApiKey), "LidarrApiKey is required.")
    .Validate(options => !string.IsNullOrWhiteSpace(options.Token) && options.Token.Length >= 24, "Token must be at least 24 characters.")
    .Validate(options => options.PathMappings.Count > 0, "At least one path mapping is required.")
    .ValidateOnStart();
builder.Services.AddHttpClient<LidarrResolver>((services, client) =>
{
    var options = services.GetRequiredService<IOptions<BridgeOptions>>().Value;
    client.BaseAddress = new Uri(options.LidarrBaseUrl.TrimEnd('/') + "/");
    client.DefaultRequestHeaders.Add("X-Api-Key", options.LidarrApiKey);
    client.Timeout = TimeSpan.FromSeconds(45);
});

var app = builder.Build();
var contentTypes = new FileExtensionContentTypeProvider();

app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/v1"))
    {
        await next();
        return;
    }

    var options = context.RequestServices.GetRequiredService<IOptions<BridgeOptions>>().Value;
    var supplied = context.Request.Headers.Authorization.ToString();
    const string prefix = "Bearer ";
    if (!supplied.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
        !FixedTimeEquals(supplied[prefix.Length..], options.Token))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "unauthorized" });
        return;
    }

    await next();
});

app.MapGet("/v1/health", async (LidarrResolver resolver, CancellationToken cancellationToken) =>
{
    var lidarrStatus = await resolver.GetStatusAsync(cancellationToken);
    return Results.Ok(new
    {
        status = "ok",
        lidarrStatus,
        time = DateTimeOffset.UtcNow
    });
});

app.MapMethods("/v1/files/{trackFileId:int}", ["GET", "HEAD"], async (
    int trackFileId,
    LidarrResolver resolver,
    HttpContext context,
    CancellationToken cancellationToken) =>
{
    var resolved = await resolver.ResolveAsync(trackFileId, cancellationToken);
    if (resolved is null)
    {
        return Results.NotFound(new { error = "track_file_not_found" });
    }

    if (!File.Exists(resolved.PhysicalPath))
    {
        return Results.NotFound(new { error = "media_file_not_found" });
    }

    contentTypes.TryGetContentType(resolved.PhysicalPath, out var contentType);
    app.Logger.LogInformation(
        "Serving Lidarr track file {TrackFileId} ({FileName})",
        trackFileId,
        Path.GetFileName(resolved.PhysicalPath));
    return Results.File(
        resolved.PhysicalPath,
        contentType ?? "application/octet-stream",
        fileDownloadName: Path.GetFileName(resolved.PhysicalPath),
        lastModified: File.GetLastWriteTimeUtc(resolved.PhysicalPath),
        enableRangeProcessing: true);
});

app.MapGet("/", () => Results.Ok(new
{
    service = "Walkman Sync Unraid Bridge",
    endpoints = new[] { "/v1/health", "/v1/files/{trackFileId}" }
}));

app.Run();

static bool FixedTimeEquals(string supplied, string expected)
{
    var left = Encoding.UTF8.GetBytes(supplied);
    var right = Encoding.UTF8.GetBytes(expected);
    return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
}

public sealed class BridgeOptions
{
    public string LidarrBaseUrl { get; init; } = "";
    public string LidarrApiKey { get; init; } = "";
    public string Token { get; init; } = "";
    public List<PathMapping> PathMappings { get; init; } = [];
}

public sealed class PathMapping
{
    public string LidarrRoot { get; init; } = "";
    public string MountedRoot { get; init; } = "";
}

public sealed record ResolvedMediaFile(int TrackFileId, string LidarrPath, string PhysicalPath, long Size);

public sealed class LidarrResolver(HttpClient httpClient, IOptions<BridgeOptions> options)
{
    public async Task<string> GetStatusAsync(CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync("api/v1/system/status", cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        return document.RootElement.TryGetProperty("version", out var version)
            ? $"connected ({version.GetString()})"
            : "connected";
    }

    public async Task<ResolvedMediaFile?> ResolveAsync(int trackFileId, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync($"api/v1/trackfile/{trackFileId}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var root = document.RootElement;
        var lidarrPath = root.GetProperty("path").GetString()
            ?? throw new InvalidOperationException("Lidarr track file has no path.");
        var size = root.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : 0;
        var physicalPath = ResolveMappedPath(lidarrPath);
        return new ResolvedMediaFile(trackFileId, lidarrPath, physicalPath, size);
    }

    private string ResolveMappedPath(string lidarrPath)
    {
        foreach (var mapping in options.Value.PathMappings.OrderByDescending(item => item.LidarrRoot.Length))
        {
            var lidarrRoot = NormalizeServerPath(mapping.LidarrRoot).TrimEnd('/');
            var candidate = NormalizeServerPath(lidarrPath);
            if (!candidate.Equals(lidarrRoot, StringComparison.Ordinal) &&
                !candidate.StartsWith(lidarrRoot + "/", StringComparison.Ordinal))
            {
                continue;
            }

            var relative = candidate[lidarrRoot.Length..].TrimStart('/');
            var mountedRoot = Path.GetFullPath(mapping.MountedRoot);
            var resolved = Path.GetFullPath(Path.Combine(
                mountedRoot,
                relative.Replace('/', Path.DirectorySeparatorChar)));
            var rootWithSeparator = mountedRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!resolved.StartsWith(rootWithSeparator, StringComparison.Ordinal) &&
                !string.Equals(resolved, mountedRoot, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Resolved media path escaped its configured read-only root.");
            }

            return resolved;
        }

        throw new InvalidOperationException("Lidarr path is outside all configured bridge mappings.");
    }

    private static string NormalizeServerPath(string path) => path.Replace('\\', '/');
}

public partial class Program;
