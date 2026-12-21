using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RaceEngineer.Core;

namespace RaceEngineer.App;

public sealed record VoiceServerReply(
    byte[] WaveAudio,
    string RequestId,
    string Transcript,
    string EngineerText,
    double? TotalLatencyMs);

public interface IVoiceServerClient
{
    Task<VoiceServerReply> QueryAsync(string wavPath, VoiceQueryTelemetry telemetry, string baseUrl, string sharedToken,
        bool allowInsecureRemote = false, CancellationToken cancellationToken = default);
}

public sealed class VoiceServerClient : IVoiceServerClient, IDisposable
{
    private const int MaxResponseBytes = 16 * 1024 * 1024;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<VoiceServerReply> QueryAsync(string wavPath, VoiceQueryTelemetry telemetry, string baseUrl, string sharedToken,
        bool allowInsecureRemote = false, CancellationToken cancellationToken = default)
    {
        var endpoint = VoiceServerEndpointPolicy.CreateQueryEndpoint(baseUrl, allowInsecureRemote);
        await using var stream = File.OpenRead(wavPath);
        using var form = new MultipartFormDataContent();
        using var audio = new StreamContent(stream);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "audio", "ptt.wav");
        form.Add(new StringContent(JsonSerializer.Serialize(telemetry, Json), Encoding.UTF8, "application/json"), "telemetry");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = form };
        request.Headers.Add("X-Request-Id", telemetry.RequestId);
        if (!string.IsNullOrWhiteSpace(sharedToken)) request.Headers.Add("X-Race-Engineer-Token", sharedToken);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"Voice Server returned {(int)response.StatusCode}: {Limit(detail, 300)}");
        }
        if (response.Content.Headers.ContentType?.MediaType is not "audio/wav" and not "audio/x-wav")
            throw new InvalidDataException("Voice Server did not return WAV audio.");
        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        while (output.Length <= MaxResponseBytes)
        {
            var read = await responseStream.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        var bytes = output.ToArray();
        if (bytes.Length is < 44 or > MaxResponseBytes) throw new InvalidDataException("Voice Server returned an invalid WAV size.");
        var requestId = Header(response, "X-Request-Id") ?? telemetry.RequestId;
        var transcript = DecodeHeader(response, "X-Transcript-B64");
        var engineerText = DecodeHeader(response, "X-Engineer-Text-B64");
        var latency = double.TryParse(Header(response, "X-Total-Latency-Ms"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : (double?)null;
        return new(bytes, requestId, transcript, engineerText, latency);
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static string DecodeHeader(HttpResponseMessage response, string name)
    {
        var encoded = Header(response, name);
        if (string.IsNullOrWhiteSpace(encoded)) return "";
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(encoded)); }
        catch { return ""; }
    }

    private static string Limit(string value, int max) => value.Length <= max ? value : value[..max];
    public void Dispose() => _http.Dispose();
}
