namespace RaceEngineer.Core;

public static class VoiceServerEndpointPolicy
{
    public static Uri CreateQueryEndpoint(string baseUrl, bool allowInsecureRemote)
    {
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/v1/race-engineer/query", UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Voice Server URL is invalid.");
        if (endpoint.Scheme == Uri.UriSchemeHttp && !endpoint.IsLoopback && !allowInsecureRemote)
            throw new InvalidOperationException(
                "Remote Voice Server HTTP is disabled because it exposes the session token and audio. Use HTTPS, or explicitly enable insecure LAN development mode.");
        return endpoint;
    }
}
