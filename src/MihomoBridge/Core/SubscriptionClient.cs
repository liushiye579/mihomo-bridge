using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MihomoBridge.Core;

public sealed record SubscriptionResult(
    string Content,
    int HttpStatus,
    int Bytes,
    long ElapsedMs)
{
    public string Sha256 => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Content)));
}

public sealed class SubscriptionException : HttpRequestException
{
    public new int StatusCode { get; }
    public int Bytes { get; }
    public long ElapsedMs { get; }

    public SubscriptionException(int statusCode, int bytes, long elapsedMs, string message) : base(message)
    {
        StatusCode = statusCode;
        Bytes = bytes;
        ElapsedMs = elapsedMs;
    }
}

public sealed class SubscriptionClient
{
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(15);
    private static readonly int Attempts = ReadAttempts();

    private static int ReadAttempts()
    {
        var raw = Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_FETCH_ATTEMPTS");
        return int.TryParse(raw, out var n) && n is >= 1 and <= 10 ? n : 4;
    }

    public async Task<SubscriptionResult> FetchAsync(string url, string? userAgent, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException("subscription address is empty in openclash UCI");

        Exception? lastError = null;
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            try
            {
                return await FetchOnceAsync(url, userAgent, ct);
            }
            catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or IOException)
                                       && !ct.IsCancellationRequested)
            {
                lastError = ex;
                StatusWriter.Log("WARN", $"subscription attempt {attempt}/{Attempts} failed: {ex.GetType().Name}: {ex.Message}");
                if (attempt < Attempts)
                {
                    try { await Task.Delay(TimeSpan.FromMilliseconds(1500), ct); }
                    catch (TaskCanceledException) { throw; }
                }
            }
        }

        throw lastError ?? new HttpRequestException("subscription fetch failed");
    }

    private static async Task<SubscriptionResult> FetchOnceAsync(string url, string? userAgent, CancellationToken ct)
    {
        // Resolve the subscription host through public DNS instead of the router resolver:
        // with OpenClash in fake-ip mode the system resolver returns 198.18.x.x which can only
        // reach the server through Mihomo rules; if OpenClash rebuilt the config without the
        // nano->nanoPort rule, fetching would deadlock. Real-IP connections still traverse TUN
        // and match the proxy fallback rule, independent of the injected rule set.
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = ConnectViaPublicDnsAsync,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        using var http = new HttpClient(handler) { Timeout = AttemptTimeout };
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(userAgent))
            req.Headers.TryAddWithoutValidation("User-Agent", userAgent);

        var sw = Stopwatch.StartNew();
        using var resp = await http.SendAsync(req, ct);
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        sw.Stop();

        if (!resp.IsSuccessStatusCode)
        {
            throw new SubscriptionException((int)resp.StatusCode, bytes.Length, sw.ElapsedMilliseconds,
                $"subscription HTTP {(int)resp.StatusCode}, bytes={bytes.Length}, elapsed={sw.ElapsedMilliseconds}ms");
        }

        var text = DecodeIfNeeded(bytes);
        if (string.IsNullOrWhiteSpace(text) || !text.Contains(':'))
            throw new InvalidDataException($"subscription content does not look like YAML (bytes={bytes.Length})");

        return new SubscriptionResult(text, (int)resp.StatusCode, bytes.Length, sw.ElapsedMilliseconds);
    }

    private static async ValueTask<Stream> ConnectViaPublicDnsAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;

        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literal))
        {
            addresses = new[] { literal };
        }
        else
        {
            addresses = await ResolveAAsync(host, ct);
        }

        if (addresses.Length == 0)
            throw new HttpRequestException($"DNS resolve failed for {host}");

        Exception? last = null;
        foreach (var ip in addresses)
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                last = ex;
            }
            catch (Exception ex)
            {
                socket.Dispose();
                last = ex;
            }
        }

        throw new HttpRequestException($"connect to {host} failed", last);
    }

    private static async Task<IPAddress[]> ResolveAAsync(string host, CancellationToken ct)
    {
        var servers = (Environment.GetEnvironmentVariable("MIHOMO_BRIDGE_DNS") ?? "223.5.5.5,119.29.29.29")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var server in servers)
        {
            if (!IPAddress.TryParse(server, out var serverIp))
                continue;
            try
            {
                var ips = await QueryDnsAAsync(host, serverIp, ct);
                if (ips.Length > 0)
                    return ips;
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
            {
                StatusWriter.Log("WARN", $"DNS query via {server} for {host} failed: {ex.Message}");
            }
        }
        return Array.Empty<IPAddress>();
    }

    private static async Task<IPAddress[]> QueryDnsAAsync(string host, IPAddress server, CancellationToken ct)
    {
        // Build a minimal recursive A query.
        var id = (ushort)RandomNumberGenerator.GetInt32(0, 65536);
        using var ms = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header[0..2], id);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..4], 0x0100); // RD
        BinaryPrimitives.WriteUInt16BigEndian(header[4..6], 1);      // QDCOUNT
        ms.Write(header);
        foreach (var label in host.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length is 0 or > 63)
                return Array.Empty<IPAddress>();
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes, 0, bytes.Length);
        }
        ms.WriteByte(0);
        Span<byte> qtail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(qtail[0..2], 1); // A
        BinaryPrimitives.WriteUInt16BigEndian(qtail[2..4], 1); // IN
        ms.Write(qtail);

        using var udp = new UdpClient(server.AddressFamily);
        udp.Client.ReceiveTimeout = 3000;
        udp.Client.SendTimeout = 3000;
        var query = ms.ToArray();
        await udp.SendAsync(query, query.Length, new IPEndPoint(server, 53));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        var result = await udp.ReceiveAsync(cts.Token);
        return ParseARecords(result.Buffer, id);
    }

    private static IPAddress[] ParseARecords(byte[] data, ushort expectedId)
    {
        if (data.Length < 12)
            return Array.Empty<IPAddress>();
        if (BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(0, 2)) != expectedId)
            return Array.Empty<IPAddress>();

        int qd = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4, 2));
        int an = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6, 2));
        int pos = 12;

        int SkipName(int p)
        {
            while (p < data.Length)
            {
                byte len = data[p];
                if (len == 0) return p + 1;
                if ((len & 0xC0) == 0xC0) return p + 2;
                p += 1 + len;
            }
            return p;
        }

        for (int i = 0; i < qd; i++)
        {
            pos = SkipName(pos);
            pos += 4;
            if (pos > data.Length) return Array.Empty<IPAddress>();
        }

        var ips = new List<IPAddress>();
        for (int i = 0; i < an && pos + 10 <= data.Length; i++)
        {
            pos = SkipName(pos);
            if (pos + 10 > data.Length) break;
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos, 2));
            ushort rdlen = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 8, 2));
            pos += 10;
            if (pos + rdlen > data.Length) break;
            if (type == 1 && rdlen == 4)
                ips.Add(new IPAddress(data.AsSpan(pos, 4)));
            pos += rdlen;
        }
        return ips.ToArray();
    }

    private static string DecodeIfNeeded(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF', ' ', '\r', '\n');
        if (text.StartsWith("---", StringComparison.Ordinal) || text.Contains("port:", StringComparison.Ordinal) ||
            text.Contains("proxies:", StringComparison.Ordinal) || text.Contains("mixed-port:", StringComparison.Ordinal))
            return text;

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(text));
            if (decoded.Contains(':'))
                return decoded;
        }
        catch (FormatException) { }
        return text;
    }
}
