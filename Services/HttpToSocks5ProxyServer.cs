using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace VpnShareBridge.Services;

public sealed class HttpToSocks5ProxyServer : IAsyncDisposable
{
    private static readonly HashSet<string> HopByHopHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "proxy-connection",
        "proxy-authenticate",
        "proxy-authorization",
        "keep-alive",
    };

    private readonly int _httpPort;
    private readonly Func<(string Host, int Port, string? Username, string? Password)> _upstreamProvider;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoopTask;

    public HttpToSocks5ProxyServer(
        int httpPort,
        Func<(string Host, int Port, string? Username, string? Password)> upstreamProvider)
    {
        _httpPort = httpPort;
        _upstreamProvider = upstreamProvider;
        _listener = new TcpListener(IPAddress.Loopback, _httpPort);
    }

    public HttpToSocks5ProxyServer(int httpPort, int socksPort)
        : this(httpPort, () => ("127.0.0.1", socksPort, null, null))
    {
    }

    public void Start()
    {
        _listener.Start(backlog: 128);
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public async ValueTask DisposeAsync()
    {
        if (!_cts.IsCancellationRequested)
            _cts.Cancel();

        try
        {
            _listener.Stop();
        }
        catch
        {
            // Ignore socket stop error.
        }

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Ignore cancellation/timeout during shutdown.
            }
        }

        _cts.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                if (!ct.IsCancellationRequested)
                    await Task.Delay(50, ct);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        client.NoDelay = true;

        NetworkStream clientStream = client.GetStream();
        TcpClient? remote = null;

        try
        {
            var (headerBytes, bodyPrefix) = await ReadHttpHeaderAsync(clientStream, ct);
            if (headerBytes.Length == 0)
                return;

            var headerText = Encoding.Latin1.GetString(headerBytes);
            var lines = headerText.Split("\r\n", StringSplitOptions.None);
            if (lines.Length == 0)
                return;

            var reqParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (reqParts.Length < 3)
            {
                await SendErrorAsync(clientStream, "HTTP/1.1 400 Bad Request", ct);
                return;
            }

            var method = reqParts[0];
            var target = reqParts[1];
            var version = reqParts[2];

            if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
            {
                var (host, port) = ParseAuthority(target, 443);
                remote = await OpenSocks5TunnelAsync(host, port, ct);
                var okBytes = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                await clientStream.WriteAsync(okBytes, ct);
                await clientStream.FlushAsync(ct);

                var remoteStream = remote.GetStream();
                if (bodyPrefix.Length > 0)
                    await remoteStream.WriteAsync(bodyPrefix, ct);

                await RelayBidirectionalAsync(clientStream, remoteStream, ct);
                return;
            }

            var isUpgrade = false;
            var hostHeader = string.Empty;
            var filteredHeaders = new List<string>(lines.Length);

            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;

                var name = line[..colon].Trim();
                var value = line[(colon + 1)..].Trim();

                if (name.Equals("Host", StringComparison.OrdinalIgnoreCase))
                    hostHeader = value;
                if (name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase))
                    isUpgrade = true;
                if (HopByHopHeaders.Contains(name))
                    continue;
                if (name.Equals("Connection", StringComparison.OrdinalIgnoreCase) && !isUpgrade)
                    continue;

                filteredHeaders.Add($"{name}: {value}");
            }

            string targetHost;
            int targetPort;
            string originPath;

            if (Uri.TryCreate(target, UriKind.Absolute, out var absoluteUri) && !string.IsNullOrEmpty(absoluteUri.Host))
            {
                targetHost = absoluteUri.Host.Trim('[', ']');
                targetPort = absoluteUri.IsDefaultPort
                    ? (absoluteUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? 443 : 80)
                    : absoluteUri.Port;
                originPath = string.IsNullOrEmpty(absoluteUri.PathAndQuery) ? "/" : absoluteUri.PathAndQuery;

                if (string.IsNullOrEmpty(hostHeader))
                {
                    var hostField = absoluteUri.IsDefaultPort ? absoluteUri.Host : $"{absoluteUri.Host}:{targetPort}";
                    filteredHeaders.Insert(0, $"Host: {hostField}");
                }
            }
            else if (!string.IsNullOrEmpty(hostHeader))
            {
                (targetHost, targetPort) = ParseAuthority(hostHeader, 80);
                originPath = target;
            }
            else
            {
                await SendErrorAsync(clientStream, "HTTP/1.1 400 Bad Request", ct);
                return;
            }

            if (!isUpgrade)
                filteredHeaders.Add("Connection: close");

            if (targetPort == _httpPort &&
                (targetHost.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                 targetHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                 targetHost.Equals("::1", StringComparison.OrdinalIgnoreCase)))
            {
                await SendErrorAsync(clientStream, "HTTP/1.1 400 Bad Request", ct);
                return;
            }

            remote = await OpenSocks5TunnelAsync(targetHost, targetPort, ct);
            var upstreamStream = remote.GetStream();

            var sb = new StringBuilder();
            sb.Append(method).Append(' ').Append(originPath).Append(' ').Append(version).Append("\r\n");
            foreach (var h in filteredHeaders)
                sb.Append(h).Append("\r\n");
            sb.Append("\r\n");

            await upstreamStream.WriteAsync(Encoding.Latin1.GetBytes(sb.ToString()), ct);
            if (bodyPrefix.Length > 0)
                await upstreamStream.WriteAsync(bodyPrefix, ct);
            await upstreamStream.FlushAsync(ct);

            await RelayBidirectionalAsync(clientStream, upstreamStream, ct);
        }
        catch (OperationCanceledException)
        {
            // Expected on stop/shutdown.
        }
        catch
        {
            try
            {
                if (client.Connected)
                    await SendErrorAsync(clientStream, "HTTP/1.1 502 Bad Gateway", ct);
            }
            catch
            {
                // Ignore errors while replying to closed socket.
            }
        }
        finally
        {
            remote?.Dispose();
        }
    }

    private async Task<TcpClient> OpenSocks5TunnelAsync(string host, int port, CancellationToken ct)
    {
        var (socksHost, socksPort, username, password) = _upstreamProvider();
        var remote = new TcpClient { NoDelay = true };
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(TimeSpan.FromSeconds(12));

        try
        {
            await remote.ConnectAsync(socksHost, socksPort, connectCts.Token);
            var stream = remote.GetStream();

            var hasCreds = !string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password);
            var greeting = hasCreds
                ? new byte[] { 0x05, 0x02, 0x00, 0x02 }
                : new byte[] { 0x05, 0x01, 0x00 };
            await stream.WriteAsync(greeting, connectCts.Token);

            var authReply = new byte[2];
            await ReadExactAsync(stream, authReply, connectCts.Token);
            if (authReply[0] != 0x05 || authReply[1] == 0xFF)
                throw new InvalidOperationException("SOCKS5 handshake rejected.");

            if (authReply[1] == 0x02)
            {
                if (!hasCreds)
                    throw new InvalidOperationException("SOCKS5 server requires PIN authentication.");

                var userBytes = Encoding.UTF8.GetBytes(username!);
                var passBytes = Encoding.UTF8.GetBytes(password!);
                var authPacket = new byte[3 + userBytes.Length + passBytes.Length];
                authPacket[0] = 0x01;
                authPacket[1] = (byte)userBytes.Length;
                Buffer.BlockCopy(userBytes, 0, authPacket, 2, userBytes.Length);
                authPacket[2 + userBytes.Length] = (byte)passBytes.Length;
                Buffer.BlockCopy(passBytes, 0, authPacket, 3 + userBytes.Length, passBytes.Length);

                await stream.WriteAsync(authPacket, connectCts.Token);
                var userAuthReply = new byte[2];
                await ReadExactAsync(stream, userAuthReply, connectCts.Token);
                if (userAuthReply[0] != 0x01 || userAuthReply[1] != 0x00)
                    throw new InvalidOperationException("SOCKS5 PIN authentication failed.");
            }
            else if (authReply[1] != 0x00)
            {
                throw new InvalidOperationException($"Unsupported SOCKS5 auth method: {authReply[1]}");
            }

            var req = BuildSocks5ConnectPacket(host, port);
            await stream.WriteAsync(req, connectCts.Token);
            await stream.FlushAsync(connectCts.Token);

            var respHead = new byte[4];
            await ReadExactAsync(stream, respHead, connectCts.Token);
            if (respHead[0] != 0x05 || respHead[1] != 0x00)
                throw new InvalidOperationException($"SOCKS5 connect failed (code {respHead[1]}).");

            switch (respHead[3])
            {
                case 0x01:
                    await ReadExactAsync(stream, new byte[6], connectCts.Token);
                    break;
                case 0x04:
                    await ReadExactAsync(stream, new byte[18], connectCts.Token);
                    break;
                case 0x03:
                {
                    var lenBuf = new byte[1];
                    await ReadExactAsync(stream, lenBuf, connectCts.Token);
                    await ReadExactAsync(stream, new byte[lenBuf[0] + 2], connectCts.Token);
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unexpected SOCKS5 ATYP: {respHead[3]}");
            }

            return remote;
        }
        catch
        {
            remote.Dispose();
            throw;
        }
    }

    private static byte[] BuildSocks5ConnectPacket(string host, int port)
    {
        var cleanHost = host.Trim('[', ']');
        using var ms = new MemoryStream(64);
        ms.WriteByte(0x05);
        ms.WriteByte(0x01);
        ms.WriteByte(0x00);

        if (IPAddress.TryParse(cleanHost, out var ip))
        {
            var addrBytes = ip.GetAddressBytes();
            ms.WriteByte(ip.AddressFamily == AddressFamily.InterNetwork ? (byte)0x01 : (byte)0x04);
            ms.Write(addrBytes, 0, addrBytes.Length);
        }
        else
        {
            var asciiHost = new IdnMapping().GetAscii(cleanHost);
            var hostBytes = Encoding.ASCII.GetBytes(asciiHost);
            if (hostBytes.Length > 255)
                throw new ArgumentException($"Hostname too long: {cleanHost}");
            ms.WriteByte(0x03);
            ms.WriteByte((byte)hostBytes.Length);
            ms.Write(hostBytes, 0, hostBytes.Length);
        }

        ms.WriteByte((byte)(port >> 8));
        ms.WriteByte((byte)(port & 0xFF));
        return ms.ToArray();
    }

    private static async Task<(byte[] HeaderBytes, byte[] BodyPrefix)> ReadHttpHeaderAsync(Stream stream, CancellationToken ct)
    {
        const int maxHeaderBytes = 65536;
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(TimeSpan.FromSeconds(15));

        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (ms.Length < maxHeaderBytes)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer, headerCts.Token);
            }
            catch (OperationCanceledException)
            {
                return (Array.Empty<byte>(), Array.Empty<byte>());
            }

            if (read <= 0)
                return (Array.Empty<byte>(), Array.Empty<byte>());

            ms.Write(buffer, 0, read);
            var span = ms.GetBuffer().AsSpan(0, (int)ms.Length);
            var idx = span.IndexOf("\r\n\r\n"u8);
            if (idx >= 0)
            {
                var header = span[..idx].ToArray();
                var prefix = span[(idx + 4)..].ToArray();
                return (header, prefix);
            }
        }

        throw new InvalidOperationException("HTTP header exceeded limit.");
    }

    private static (string Host, int Port) ParseAuthority(string authority, int defaultPort)
    {
        authority = authority.Trim();
        if (authority.StartsWith('['))
        {
            var end = authority.IndexOf(']');
            if (end < 0)
                throw new ArgumentException($"Invalid IPv6 authority: {authority}");
            var host = authority[1..end];
            var tail = authority[(end + 1)..];
            if (tail.StartsWith(':') && int.TryParse(tail[1..], out var p6))
                return (host, p6);
            return (host, defaultPort);
        }

        var colon = authority.LastIndexOf(':');
        if (colon > 0 && int.TryParse(authority[(colon + 1)..], out var port))
            return (authority[..colon], port);

        return (authority, defaultPort);
    }

    private static async Task RelayBidirectionalAsync(NetworkStream client, NetworkStream remote, CancellationToken ct)
    {
        var up = PumpAsync(client, remote, ct);
        var down = PumpAsync(remote, client, ct);
        await Task.WhenAll(up, down);
    }

    private static async Task PumpAsync(NetworkStream src, NetworkStream dst, CancellationToken ct)
    {
        var buffer = new byte[65536];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await src.ReadAsync(buffer, ct);
                if (read <= 0) break;
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        catch
        {
            // Connection closed or canceled.
        }
        finally
        {
            try
            {
                dst.Socket.Shutdown(SocketShutdown.Send);
            }
            catch
            {
                // Ignore if already closed.
            }
        }
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(offset), ct);
            if (n <= 0)
                throw new EndOfStreamException("Unexpected EOF from SOCKS5 server.");
            offset += n;
        }
    }

    private static async Task SendErrorAsync(Stream stream, string statusLine, CancellationToken ct)
    {
        var bytes = Encoding.ASCII.GetBytes($"{statusLine}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }
}
