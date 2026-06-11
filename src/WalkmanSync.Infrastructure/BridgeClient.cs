using System.Net.Http.Headers;
using System.Text.Json;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class BridgeClient : IBridgeClient
{
    private readonly HttpClient _httpClient;
    private readonly Uri _baseUri;
    private readonly string _token;

    public BridgeClient(string baseUrl, string token, HttpClient? httpClient = null)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("Bridge token is required.", nameof(token));
        }

        _baseUri = HttpEndpoint.RequireSecureBaseUri(baseUrl, "Bridge URL");
        _token = token;
        _httpClient = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<BridgeHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, "v1/health");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var root = document.RootElement;
        return new BridgeHealth(
            root.GetProperty("status").GetString() ?? "unknown",
            root.GetProperty("lidarrStatus").GetString() ?? "unknown",
            root.TryGetProperty("time", out var time)
                ? time.GetDateTimeOffset()
                : DateTimeOffset.UtcNow);
    }

    public async Task<Stream> OpenFileAsync(
        int trackFileId,
        long offset = 0,
        CancellationToken cancellationToken = default)
    {
        var request = CreateRequest(HttpMethod.Get, $"v1/files/{trackFileId}");
        if (offset > 0)
        {
            request.Headers.Range = new RangeHeaderValue(offset, null);
        }

        var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        request.Dispose();
        if (offset > 0 && response.StatusCode != System.Net.HttpStatusCode.PartialContent)
        {
            response.Dispose();
            throw new InvalidOperationException("The bridge did not honor the resume range request.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            response.Dispose();
            throw new InvalidOperationException($"Bridge file request failed ({(int)response.StatusCode}): {body}");
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return new ResponseOwnedStream(stream, response);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath)
    {
        var request = new HttpRequestMessage(method, new Uri(_baseUri, relativePath));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return request;
    }

    private sealed class ResponseOwnedStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) =>
            inner.CopyToAsync(destination, bufferSize, cancellationToken);
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            response.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
