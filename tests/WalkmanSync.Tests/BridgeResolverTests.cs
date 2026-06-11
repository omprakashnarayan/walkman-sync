using System.Net;
using System.Text;
using Microsoft.Extensions.Options;

namespace WalkmanSync.Tests;

public sealed class BridgeResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "walkmansync-bridge-tests", Guid.NewGuid().ToString("N"));

    public BridgeResolverTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task ResolvesOnlyThroughConfiguredMapping()
    {
        var file = Path.Combine(_root, "Artist", "Song.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [1, 2, 3]);
        var resolver = CreateResolver("""{"id":7,"path":"/music/Artist/Song.flac","size":3}""");

        var result = await resolver.ResolveAsync(7, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(Path.GetFullPath(file), result.PhysicalPath);
    }

    [Fact]
    public async Task RejectsPathTraversal()
    {
        var resolver = CreateResolver("""{"id":7,"path":"/music/../secret.flac","size":3}""");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => resolver.ResolveAsync(7, CancellationToken.None));
    }

    private LidarrResolver CreateResolver(string responseJson)
    {
        var client = new HttpClient(new StaticHandler(responseJson))
        {
            BaseAddress = new Uri("http://lidarr/")
        };
        var options = Options.Create(new BridgeOptions
        {
            LidarrBaseUrl = "http://lidarr/",
            LidarrApiKey = "key",
            Token = "123456789012345678901234",
            PathMappings =
            [
                new PathMapping { LidarrRoot = "/music", MountedRoot = _root }
            ]
        });
        return new LidarrResolver(client, options);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private sealed class StaticHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }
}
