using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

/// <summary>
/// Real in-process local loopback HTTP/1.1 streaming proxy (http://127.0.0.1:&lt;port&gt;/proxy?u=...).
/// Why loopback TCP instead of WebResourceRequested?
///  - Zero DNS/TLS hangs on unmapped virtual hosts (http://127.0.0.1 is a W3C Potentially Trustworthy Origin,
///    so Chromium/WebView2 never blocks it as Mixed-Content from https://lume.app).
///  - Zero admin / URLACL required (binds directly to 127.0.0.1 ephemeral port 0).
///  - True zero-copy progressive streaming for infinite live MPEG-TS channels AND HTTP Range seeking for VOD MP4/MKV.
///  - Follows 302 CDN redirects (e.g. Cloudflare -> SingularCDN edge tokens) and rewrites HLS .m3u8 relative URIs.
/// </summary>
public static class IptvStreamProxy
{
    private static readonly object Sync = new();
    private static readonly HttpClient Http = CreateHttp();

    private static TcpListener? _listener;
    private static CancellationTokenSource? _cts;
    private static int _port;

    public static string BaseUrl => _port > 0 ? $"http://127.0.0.1:{_port}" : "";

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(12),
            PooledConnectionLifetime = TimeSpan.FromMinutes(3),
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, _, _, _) => true
            }
        };
        var c = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        return c;
    }

    public static string EnsureStarted()
    {
        lock (Sync)
        {
            if (_listener != null && _port > 0)
                return BaseUrl;

            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start(64);
            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;

            var listener = _listener;
            var ct = _cts.Token;
            _ = Task.Run(() => AcceptLoopAsync(listener, ct), ct);
            return BaseUrl;
        }
    }

    public static void Stop()
    {
        lock (Sync)
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            _cts?.Dispose();
            _cts = null;
            _port = 0;
        }
    }

    private static async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
                client.NoDelay = true;
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { client?.Dispose(); } catch { }
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private static async Task HandleClientAsync(TcpClient client, CancellationToken appCt)
    {
        using (client)
        {
            bool headersWritten = false;
            try
            {
                using var net = client.GetStream();
                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(appCt);
                headerCts.CancelAfter(TimeSpan.FromSeconds(10));

                var rawHeader = await ReadHttpHeaderAsync(net, headerCts.Token);
                if (string.IsNullOrEmpty(rawHeader)) return;

                var lines = rawHeader.Split("\r\n", StringSplitOptions.None);
                if (lines.Length == 0) return;

                var reqParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (reqParts.Length < 2) return;

                var method = reqParts[0].ToUpperInvariant();
                var rawTarget = reqParts[1];

                string? rangeHeader = null;
                for (int i = 1; i < lines.Length; i++)
                {
                    var colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    var hName = lines[i][..colon].Trim();
                    if (hName.Equals("Range", StringComparison.OrdinalIgnoreCase))
                        rangeHeader = lines[i][(colon + 1)..].Trim();
                }

                if (method == "OPTIONS")
                {
                    await WriteSimpleResponseAsync(net, 204, "No Content", "text/plain", Array.Empty<byte>(), appCt);
                    return;
                }

                var qIdx = rawTarget.IndexOf('?');
                var path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
                var query = qIdx >= 0 ? rawTarget[(qIdx + 1)..] : "";

                if (path.Equals("/health", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteSimpleResponseAsync(net, 200, "OK", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("ok"), appCt);
                    return;
                }

                if (!path.Equals("/proxy", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteSimpleResponseAsync(net, 404, "Not Found", "text/plain", Encoding.UTF8.GetBytes("Not found"), appCt);
                    return;
                }

                var targetUrl = ParseQueryParam(query, "u");
                if (string.IsNullOrWhiteSpace(targetUrl) ||
                    (!targetUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                     !targetUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    await WriteSimpleResponseAsync(net, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Invalid target URL"), appCt);
                    return;
                }

                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(appCt);
                connectCts.CancelAfter(TimeSpan.FromSeconds(18));

                var resp = await SendUpstreamAsync(method, targetUrl, rangeHeader, "VLC/3.0.20 LibVLC/3.0.20", connectCts.Token);
                if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotAcceptable)
                {
                    resp.Dispose();
                    resp = await SendUpstreamAsync(method, targetUrl, rangeHeader,
                        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
                        connectCts.Token);
                }

                using (resp)
                {
                    var finalUri = resp.RequestMessage?.RequestUri ?? new Uri(targetUrl);
                    var statusCode = (int)resp.StatusCode;
                    var reason = string.IsNullOrWhiteSpace(resp.ReasonPhrase) ? "OK" : resp.ReasonPhrase;
                    var contentType = resp.Content.Headers.ContentType?.ToString() ?? GuessContentType(finalUri.AbsolutePath);

                    bool isM3u8 =
                        contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) ||
                        contentType.Contains("m3u", StringComparison.OrdinalIgnoreCase) ||
                        finalUri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
                        finalUri.AbsolutePath.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase);

                    if (isM3u8 && statusCode is >= 200 and < 300 && method != "HEAD")
                    {
                        var text = await resp.Content.ReadAsStringAsync(connectCts.Token);
                        var trimmedStart = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                        if (trimmedStart.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
                        {
                            var rewritten = RewriteM3u8(text, finalUri);
                            var bodyBytes = Encoding.UTF8.GetBytes(rewritten);
                            await WriteSimpleResponseAsync(net, 200, "OK", "application/vnd.apple.mpegurl; charset=utf-8", bodyBytes, appCt);
                            return;
                        }
                        else
                        {
                            var bodyBytes = Encoding.UTF8.GetBytes(text);
                            await WriteSimpleResponseAsync(net, statusCode, reason, contentType, bodyBytes, appCt);
                            return;
                        }
                    }

                    // Stream video segments (.ts), live streams, or VOD (.mp4/.mkv) progressively
                    var hdr = new StringBuilder(512);
                    hdr.Append($"HTTP/1.1 {statusCode} {reason}\r\n");
                    hdr.Append($"Content-Type: {contentType}\r\n");
                    hdr.Append("Access-Control-Allow-Origin: *\r\n");
                    hdr.Append("Access-Control-Allow-Private-Network: true\r\n");
                    hdr.Append("Access-Control-Expose-Headers: Content-Length, Content-Range, Accept-Ranges\r\n");
                    hdr.Append("Cache-Control: no-store\r\n");
                    if (resp.Content.Headers.ContentLength.HasValue)
                        hdr.Append($"Content-Length: {resp.Content.Headers.ContentLength.Value}\r\n");
                    if (resp.Content.Headers.ContentRange != null)
                        hdr.Append($"Content-Range: {resp.Content.Headers.ContentRange}\r\n");
                    if (resp.Headers.AcceptRanges.Count > 0)
                        hdr.Append($"Accept-Ranges: {string.Join(", ", resp.Headers.AcceptRanges)}\r\n");
                    hdr.Append("Connection: close\r\n\r\n");

                    var hdrBytes = Encoding.ASCII.GetBytes(hdr.ToString());
                    headersWritten = true;
                    await net.WriteAsync(hdrBytes, appCt);

                    if (method == "HEAD")
                    {
                        await net.FlushAsync(appCt);
                        return;
                    }

                    await using var upstream = await resp.Content.ReadAsStreamAsync(appCt);
                    var buf = ArrayPool<byte>.Shared.Rent(32768);
                    try
                    {
                        while (!appCt.IsCancellationRequested)
                        {
                            int n = await upstream.ReadAsync(buf.AsMemory(0, buf.Length), appCt);
                            if (n <= 0) break;
                            await net.WriteAsync(buf.AsMemory(0, n), appCt);
                        }
                        await net.FlushAsync(appCt);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buf);
                    }
                }
            }
            catch
            {
                // Client closed connection, channel switched, or upstream error
                if (!headersWritten)
                {
                    try
                    {
                        if (client.Connected)
                        {
                            using var net = client.GetStream();
                            await WriteSimpleResponseAsync(net, 502, "Bad Gateway", "text/plain", Encoding.UTF8.GetBytes("Upstream error"), CancellationToken.None);
                        }
                    }
                    catch { }
                }
            }
        }
    }

    private static Task<HttpResponseMessage> SendUpstreamAsync(
        string method, string url, string? rangeHeader, string userAgent, CancellationToken ct)
    {
        var req = new HttpRequestMessage(method == "HEAD" ? HttpMethod.Head : HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        if (!string.IsNullOrWhiteSpace(rangeHeader))
            req.Headers.TryAddWithoutValidation("Range", rangeHeader);
        return Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task<string> ReadHttpHeaderAsync(NetworkStream net, CancellationToken ct)
    {
        var ms = new MemoryStream(1024);
        var buf = new byte[1024];
        while (ms.Length < 32768)
        {
            int n = await net.ReadAsync(buf.AsMemory(0, buf.Length), ct);
            if (n <= 0) break;
            ms.Write(buf, 0, n);
            var span = ms.GetBuffer().AsSpan(0, (int)ms.Length);
            int idx = span.IndexOf("\r\n\r\n"u8);
            if (idx >= 0)
                return Encoding.UTF8.GetString(span[..idx]);
        }
        return "";
    }

    private static async Task WriteSimpleResponseAsync(
        NetworkStream net, int statusCode, string reason, string contentType, byte[] body, CancellationToken ct)
    {
        var sb = new StringBuilder(384);
        sb.Append($"HTTP/1.1 {statusCode} {reason}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {body.Length}\r\n");
        sb.Append("Access-Control-Allow-Origin: *\r\n");
        sb.Append("Access-Control-Allow-Methods: GET, HEAD, OPTIONS\r\n");
        sb.Append("Access-Control-Allow-Headers: *\r\n");
        sb.Append("Access-Control-Allow-Private-Network: true\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("Connection: close\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await net.WriteAsync(headerBytes, ct);
        if (body.Length > 0)
            await net.WriteAsync(body, ct);
        await net.FlushAsync(ct);
    }

    private static string RewriteM3u8(string manifest, Uri baseUri)
    {
        var lines = manifest.Split('\n');
        var sb = new StringBuilder(manifest.Length + 512);

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();

            if (string.IsNullOrEmpty(trimmed))
            {
                sb.Append('\n');
                continue;
            }

            if (trimmed.StartsWith('#'))
            {
                if (trimmed.Contains("URI=\"", StringComparison.OrdinalIgnoreCase))
                {
                    line = Regex.Replace(line, @"URI=""([^""]+)""", m =>
                    {
                        var abs = ResolveAbsolute(baseUri, m.Groups[1].Value);
                        return $"URI=\"{BuildProxyUrl(abs)}\"";
                    }, RegexOptions.IgnoreCase);
                }
                sb.Append(line).Append('\n');
            }
            else
            {
                var abs = ResolveAbsolute(baseUri, trimmed);
                sb.Append(BuildProxyUrl(abs)).Append('\n');
            }
        }
        return sb.ToString();
    }

    private static string ResolveAbsolute(Uri baseUri, string refUrl)
    {
        if (refUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            refUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return refUrl;
        return new Uri(baseUri, refUrl).AbsoluteUri;
    }

    private static string BuildProxyUrl(string target) =>
        $"{BaseUrl}/proxy?u={Uri.EscapeDataString(target)}";

    private static string ParseQueryParam(string query, string key)
    {
        if (string.IsNullOrWhiteSpace(query)) return "";
        var trimmed = query.TrimStart('?');
        foreach (var part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var k = part[..eq];
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return "";
    }

    private static string GuessContentType(string path)
    {
        var p = (path ?? "").ToLowerInvariant();
        if (p.EndsWith(".m3u8") || p.EndsWith(".m3u")) return "application/vnd.apple.mpegurl";
        if (p.EndsWith(".ts")) return "video/mp2t";
        if (p.EndsWith(".mp4") || p.EndsWith(".m4v")) return "video/mp4";
        if (p.EndsWith(".mkv")) return "video/x-matroska";
        if (p.EndsWith(".webm")) return "video/webm";
        return "application/octet-stream";
    }
}
