using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Rechner;

/// <summary>
/// One request to a door of JulOS (the hub), shared by <see cref="JulosHosts"/> and <see cref="JulosUpdates"/>: the address is checked first (the key goes only to https or a private network), the key and the person travel as headers,
/// the body is bounded and every call has a time limit; a failure is a reply that did not reach, never an exception.
/// </summary>
// stopgap: belongs in base (CODE-07). The base has no public client for a door of the hub: its guarded connection (HubDirectory.GuardedConnectAsync) is internal. The address is checked before every call (UrlOk); the check of what a
// name resolves to at the moment of connecting is the base's to give.
public static class HubHttp
{
    public const int MaxBody = 700_000;

    /// <summary>What JulOS said: its HTTP status and the JSON (the JSON is null when there was none or it was no JSON); <see cref="Reached"/> is false when nothing came back at all.</summary>
    public readonly record struct Reply(bool Reached, int Status, JsonElement Body)
    {
        public string Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
    }

    /// <summary>A client with no redirect, no proxy and no cookie; a test passes a handler that reaches a made-up JulOS in memory.</summary>
    public static HttpClient Client(HttpMessageHandler? handler = null) =>
        new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>http only to this machine or an address inside a private network, https anywhere (the same rule as the base's for a hub address). The key never goes to anything else.</summary>
    public static bool UrlOk(Uri uri)
    {
        if (uri.UserInfo.Length > 0 || uri.Fragment.Length > 0) return false;
        if (uri.Scheme == Uri.UriSchemeHttps) return true;
        if (uri.Scheme != Uri.UriSchemeHttp) return false;
        var host = uri.Host.Trim('[', ']');
        if (host == "localhost" || !host.Contains('.') && !host.Contains(':')) return true;
        if (!IPAddress.TryParse(host, out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and <= 31);
    }

    public static async Task<Reply> Send(HttpClient http, HubDoor door, string sub, HttpMethod method, string path, object? body, TimeSpan limit, CancellationToken ct)
    {
        if (!Uri.TryCreate(door.Base.TrimEnd('/') + path, UriKind.Absolute, out var uri) || !UrlOk(uri)) return default;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        try
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", door.Key);
            request.Headers.TryAddWithoutValidation("X-JulOS-Person", sub);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            // bytes with a length: a door that bounds its body wants one
            if (body is not null) { request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body)); request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = Encoding.UTF8.WebName }; }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int n;
            while ((n = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                buffer.Write(chunk, 0, n);
                if (buffer.Length > MaxBody) return new(true, (int)response.StatusCode, default);
            }
            JsonElement json = default;
            if (buffer.Length > 0)
                try { json = JsonDocument.Parse(buffer.ToArray()).RootElement.Clone(); } catch (JsonException) { }
            return new(true, (int)response.StatusCode, json);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested) throw;
            return default;
        }
    }
}
