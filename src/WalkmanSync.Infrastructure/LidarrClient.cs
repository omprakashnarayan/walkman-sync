using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class LidarrClient : ILidarrClient
{
    private readonly HttpClient _httpClient;
    private readonly Uri _baseUri;

    public LidarrClient(string baseUrl, string apiKey, HttpClient? httpClient = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("Lidarr API key is required.", nameof(apiKey));
        }

        _baseUri = HttpEndpoint.RequireSecureBaseUri(baseUrl, "Lidarr URL");
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        _httpClient.DefaultRequestHeaders.Remove("X-Api-Key");
        _httpClient.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
    }

    public async Task<LidarrStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        using var document = await GetDocumentAsync("api/v1/system/status", cancellationToken);
        var root = document.RootElement;
        return new LidarrStatus(
            String(root, "version") ?? "unknown",
            String(root, "appName") ?? "Lidarr",
            String(root, "instanceName") ?? "Lidarr");
    }

    public async Task<IReadOnlyList<LidarrTrackFile>> GetTrackFilesAsync(
        CancellationToken cancellationToken = default)
    {
        using var artistsDocument = await GetDocumentAsync("api/v1/artist", cancellationToken);
        var results = new List<LidarrTrackFile>();

        foreach (var artist in artistsDocument.RootElement.EnumerateArray())
        {
            var artistId = artist.GetProperty("id").GetInt32();
            var artistName = String(artist, "artistName") ?? "Unknown Artist";
            using var albumsDocument = await GetDocumentAsync(
                $"api/v1/album?artistId={artistId}",
                cancellationToken);
            var albums = albumsDocument.RootElement.EnumerateArray().ToDictionary(
                album => album.GetProperty("id").GetInt32(),
                album => String(album, "title") ?? "Unknown Album");

            using var tracksDocument = await GetDocumentAsync(
                $"api/v1/track?artistId={artistId}",
                cancellationToken);
            var tracksByFileId = tracksDocument.RootElement.EnumerateArray()
                .Where(track =>
                    track.TryGetProperty("trackFileId", out var fileId) &&
                    fileId.ValueKind == JsonValueKind.Number &&
                    fileId.GetInt32() > 0)
                .GroupBy(track => track.GetProperty("trackFileId").GetInt32())
                .ToDictionary(group => group.Key, group => group.First().Clone());

            using var filesDocument = await GetDocumentAsync(
                $"api/v1/trackfile?artistId={artistId}",
                cancellationToken);
            foreach (var file in filesDocument.RootElement.EnumerateArray())
            {
                var id = file.GetProperty("id").GetInt32();
                if (!tracksByFileId.TryGetValue(id, out var track))
                {
                    continue;
                }

                var path = String(file, "path") ?? "";
                var albumId = file.TryGetProperty("albumId", out var fileAlbum)
                    ? fileAlbum.GetInt32()
                    : track.TryGetProperty("albumId", out var trackAlbum)
                        ? trackAlbum.GetInt32()
                        : 0;
                var duration = track.TryGetProperty("duration", out var durationValue)
                    ? durationValue.GetInt32()
                    : track.TryGetProperty("durationMs", out durationValue)
                        ? durationValue.GetInt32()
                        : 0;

                results.Add(new LidarrTrackFile(
                    id,
                    artistId,
                    albumId,
                    path,
                    file.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
                    String(track, "title") ?? Path.GetFileNameWithoutExtension(path),
                    [artistName],
                    albums.GetValueOrDefault(albumId, "Unknown Album"),
                    duration,
                    String(track, "isrc"),
                    Path.GetExtension(path).TrimStart('.').ToLowerInvariant()));
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<LidarrAlbumCandidate>> LookupAlbumsAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        using var document = await GetDocumentAsync(
            $"api/v1/album/lookup?term={Uri.EscapeDataString(query)}",
            cancellationToken);
        return document.RootElement.EnumerateArray().Select(album =>
        {
            var artist = album.TryGetProperty("artist", out var artistElement)
                ? String(artistElement, "artistName") ?? "Unknown Artist"
                : "Unknown Artist";
            return new LidarrAlbumCandidate(
                album.TryGetProperty("id", out var id) && id.GetInt32() > 0 ? id.GetInt32() : null,
                String(album, "title") ?? "Unknown Album",
                artist,
                String(album, "foreignAlbumId"),
                album.TryGetProperty("monitored", out var monitored) && monitored.GetBoolean(),
                album.GetRawText());
        }).ToArray();
    }

    public async Task<int> AddAlbumAsync(
        LidarrAlbumCandidate album,
        int qualityProfileId,
        string rootFolderPath,
        CancellationToken cancellationToken = default)
    {
        if (album.Id is > 0)
        {
            return album.Id.Value;
        }

        if (string.IsNullOrWhiteSpace(album.SourcePayload))
        {
            throw new InvalidOperationException("The selected album did not originate from Lidarr lookup.");
        }

        var node = JsonNode.Parse(album.SourcePayload)?.AsObject()
            ?? throw new InvalidOperationException("Lidarr lookup payload was invalid.");
        node["monitored"] = true;
        node["profileId"] = qualityProfileId;
        node["addOptions"] = new JsonObject { ["searchForNewAlbum"] = false };
        if (node["artist"] is JsonObject artist)
        {
            artist["monitored"] = true;
            artist["qualityProfileId"] = qualityProfileId;
            artist["rootFolderPath"] = rootFolderPath;
            artist["addOptions"] = new JsonObject { ["searchForMissingAlbums"] = false };
        }

        using var response = await _httpClient.PostAsJsonAsync(
            BuildUri("api/v1/album"),
            node,
            cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Lidarr add album failed ({(int)response.StatusCode}): {body}");
        }

        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetInt32();
    }

    public async Task QueueAlbumSearchAsync(int albumId, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsJsonAsync(
            BuildUri("api/v1/command"),
            new { name = "AlbumSearch", albumIds = new[] { albumId } },
            cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Lidarr album search failed ({(int)response.StatusCode}): {body}");
        }
    }

    private async Task<JsonDocument> GetDocumentAsync(string relativePath, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(BuildUri(relativePath), cancellationToken);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            using var reader = new StreamReader(stream);
            throw new InvalidOperationException(
                $"Lidarr request failed ({(int)response.StatusCode}): {await reader.ReadToEndAsync(cancellationToken)}");
        }

        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private Uri BuildUri(string relativePath) => new(_baseUri, relativePath);

    private static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
