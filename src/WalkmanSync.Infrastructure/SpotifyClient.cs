using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class SpotifyClient : ISpotifyClient
{
    private static readonly string[] Scopes =
    [
        "user-library-read",
        "playlist-read-private",
        "playlist-read-collaborative"
    ];

    private readonly HttpClient _httpClient;

    public SpotifyClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
    }

    public async Task<SpotifyToken> AuthenticateAsync(
        string clientId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new ArgumentException("Spotify client ID is required.", nameof(clientId));
        }

        var port = GetAvailablePort();
        var redirectUri = $"http://127.0.0.1:{port}/callback/";
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(64));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(24));
        var authorizationUri =
            "https://accounts.spotify.com/authorize?" +
            $"client_id={Uri.EscapeDataString(clientId)}&response_type=code" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            $"&scope={Uri.EscapeDataString(string.Join(' ', Scopes))}" +
            $"&code_challenge_method=S256&code_challenge={challenge}&state={state}";

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();
        Process.Start(new ProcessStartInfo(authorizationUri) { UseShellExecute = true });

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var context = await listener.GetContextAsync().WaitAsync(timeout.Token);
        var query = context.Request.QueryString;

        const string responseText = """
            <!doctype html><html><body style="font-family:Segoe UI;padding:2rem">
            <h2>Walkman Sync authorization received</h2>
            <p>You can close this window and return to the application.</p>
            </body></html>
            """;
        var responseBytes = Encoding.UTF8.GetBytes(responseText);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = responseBytes.Length;
        await context.Response.OutputStream.WriteAsync(responseBytes, timeout.Token);
        context.Response.Close();

        if (!string.Equals(query["state"], state, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Spotify returned an invalid OAuth state.");
        }

        if (!string.IsNullOrWhiteSpace(query["error"]))
        {
            throw new InvalidOperationException($"Spotify authorization failed: {query["error"]}");
        }

        var code = query["code"] ?? throw new InvalidOperationException("Spotify did not return an authorization code.");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = verifier
            })
        };
        return await ReadTokenAsync(request, null, cancellationToken);
    }

    public async Task<SpotifyToken> RefreshAsync(
        string clientId,
        SpotifyToken token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = token.RefreshToken
            })
        };
        return await ReadTokenAsync(request, token.RefreshToken, cancellationToken);
    }

    public async Task<IReadOnlyList<SpotifyTrack>> GetSavedTracksAsync(
        SpotifyToken token,
        CancellationToken cancellationToken = default)
    {
        var tracks = new List<SpotifyTrack>();
        await foreach (var item in GetPagedItemsAsync(
                           "https://api.spotify.com/v1/me/tracks?limit=50",
                           token,
                           cancellationToken))
        {
            var element = item.TryGetProperty("track", out var wrapped) ? wrapped : item;
            if (TryParseTrack(element, out var track))
            {
                tracks.Add(track);
            }
        }

        return tracks;
    }

    public async Task<IReadOnlyList<SpotifyPlaylist>> GetPlaylistsAsync(
        SpotifyToken token,
        CancellationToken cancellationToken = default)
    {
        var playlists = new List<SpotifyPlaylist>();
        await foreach (var item in GetPagedItemsAsync(
                           "https://api.spotify.com/v1/me/playlists?limit=50",
                           token,
                           cancellationToken))
        {
            var id = String(item, "id");
            var name = String(item, "name");
            if (id is null || name is null)
            {
                continue;
            }

            playlists.Add(new SpotifyPlaylist(
                id,
                name,
                String(item, "description"),
                item.TryGetProperty("items", out var tracks) && tracks.TryGetProperty("total", out var total)
                    ? total.GetInt32()
                    : item.TryGetProperty("tracks", out tracks) && tracks.TryGetProperty("total", out total)
                        ? total.GetInt32()
                        : 0,
                item.TryGetProperty("collaborative", out var collaborative) && collaborative.GetBoolean()));
        }

        return playlists;
    }

    public async Task<IReadOnlyList<SpotifyTrack>> GetPlaylistTracksAsync(
        SpotifyToken token,
        string playlistId,
        CancellationToken cancellationToken = default)
    {
        var tracks = new List<SpotifyTrack>();
        var url = $"https://api.spotify.com/v1/playlists/{Uri.EscapeDataString(playlistId)}/items?limit=50";
        await foreach (var item in GetPagedItemsAsync(url, token, cancellationToken))
        {
            var element = item.TryGetProperty("track", out var wrapped)
                ? wrapped
                : item.TryGetProperty("item", out wrapped)
                    ? wrapped
                    : item;
            if (TryParseTrack(element, out var track))
            {
                tracks.Add(track);
            }
        }

        return tracks;
    }

    private async IAsyncEnumerable<JsonElement> GetPagedItemsAsync(
        string initialUrl,
        SpotifyToken token,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? next = initialUrl;
        while (!string.IsNullOrWhiteSpace(next))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.Authorization = new AuthenticationHeaderValue(token.TokenType, token.AccessToken);
            using var response = await SendWithRateLimitRetryAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
            if (document.RootElement.TryGetProperty("items", out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    yield return item.Clone();
                }
            }

            next = String(document.RootElement, "next");
        }
    }

    private async Task<HttpResponseMessage> SendWithRateLimitRetryAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode != HttpStatusCode.TooManyRequests)
        {
            return response;
        }

        var retry = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2);
        response.Dispose();
        await Task.Delay(retry, cancellationToken);
        using var retryRequest = new HttpRequestMessage(request.Method, request.RequestUri);
        retryRequest.Headers.Authorization = request.Headers.Authorization;
        return await _httpClient.SendAsync(retryRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private async Task<SpotifyToken> ReadTokenAsync(
        HttpRequestMessage request,
        string? existingRefreshToken,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Spotify token request failed ({(int)response.StatusCode}): {body}");
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        return new SpotifyToken(
            root.GetProperty("access_token").GetString()!,
            String(root, "refresh_token") ?? existingRefreshToken
                ?? throw new InvalidOperationException("Spotify did not return a refresh token."),
            DateTimeOffset.UtcNow.AddSeconds(root.GetProperty("expires_in").GetInt32()),
            String(root, "token_type") ?? "Bearer");
    }

    private static bool TryParseTrack(JsonElement element, out SpotifyTrack track)
    {
        track = default!;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var id = String(element, "id");
        var title = String(element, "name");
        if (id is null || title is null)
        {
            return false;
        }

        var artists = element.TryGetProperty("artists", out var artistElements)
            ? artistElements.EnumerateArray()
                .Select(artist => String(artist, "name"))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Cast<string>()
                .ToArray()
            : [];
        var album = element.TryGetProperty("album", out var albumElement)
            ? String(albumElement, "name") ?? "Unknown Album"
            : "Unknown Album";
        var isrc = element.TryGetProperty("external_ids", out var externalIds)
            ? String(externalIds, "isrc")
            : null;

        track = new SpotifyTrack(
            id,
            title,
            artists,
            album,
            element.TryGetProperty("duration_ms", out var duration) ? duration.GetInt32() : 0,
            isrc,
            element.TryGetProperty("disc_number", out var disc) ? disc.GetInt32() : 1,
            element.TryGetProperty("track_number", out var number) ? number.GetInt32() : 0,
            String(element, "uri"));
        return true;
    }

    private static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int GetAvailablePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
