namespace WalkmanSync.Infrastructure;

internal static class HttpEndpoint
{
    public static Uri RequireSecureBaseUri(string value, string name)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri))
        {
            throw new ArgumentException($"{name} must be an absolute URL.");
        }

        var loopback = uri.IsLoopback;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !(loopback && string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException($"{name} must use HTTPS. HTTP is allowed only for loopback development.");
        }

        return new Uri(uri.ToString().TrimEnd('/') + "/");
    }
}
