using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace VpnShareBridge.Services;

public sealed class CompanionDeviceInfo
{
    public string Name { get; init; } = "Android";
    public string Ip { get; init; } = string.Empty;
    public int SocksPort { get; init; } = 10880;
    public bool VpnActive { get; init; }
    public bool AuthRequired { get; init; }
}

public sealed class CompanionBridgeService
{
    public const int DiscoveryPort = 45880;
    public const int StatusPort = 10881;
    private const string DiscoverMagic = "VPNSHARE_DISCOVER_V1";

    public async Task<CompanionDeviceInfo?> DiscoverAsync(AppSettings settings, CancellationToken ct)
    {
        // 1. Direct TCP status probe on saved PhoneIp (works reliably even when Android VPN swallows UDP replies).
        if (IPAddress.TryParse(settings.PhoneIp, out var savedIp) &&
            savedIp.AddressFamily == AddressFamily.InterNetwork)
        {
            var direct = await ProbeTcpStatusAsync(settings.PhoneIp, StatusPort, 500, ct).ConfigureAwait(false);
            if (direct is not null)
                return direct;
        }

        // 2. Fast UDP broadcast probe (works instantly when VPN isn't blocking LAN UDP).
        var udpFound = await ProbeUdpAsync(settings, ct).ConfigureAwait(false);
        if (udpFound is not null)
            return udpFound;

        // 3. Fast parallel TCP scan on port 10881 across active IPv4 /24 subnets (finds phone even if IP changed under VPN).
        var subnetHosts = await ScanSubnetStatusPortAsync(ct).ConfigureAwait(false);
        foreach (var host in subnetHosts)
        {
            var info = await ProbeTcpStatusAsync(host, StatusPort, 600, ct).ConfigureAwait(false);
            if (info is not null)
                return info;
        }

        return null;
    }

    private static async Task<CompanionDeviceInfo?> ProbeTcpStatusAsync(
        string host,
        int port,
        int timeoutMs,
        CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient { NoDelay = true };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            await client.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            var req = Encoding.ASCII.GetBytes($"GET /status HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(req, timeoutCts.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);

            using var ms = new MemoryStream();
            var buf = new byte[2048];
            while (ms.Length < 16384)
            {
                var n = await stream.ReadAsync(buf, timeoutCts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
            }

            var raw = Encoding.UTF8.GetString(ms.ToArray());
            var split = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var body = split >= 0 ? raw[(split + 4)..] : raw;
            return ParseStatusJson(body, host);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<CompanionDeviceInfo?> ProbeUdpAsync(AppSettings settings, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient();
            udp.EnableBroadcast = true;

            var payload = Encoding.UTF8.GetBytes(DiscoverMagic);
            var targets = new List<IPEndPoint> { new(IPAddress.Broadcast, DiscoveryPort) };

            foreach (var bcast in GetSubnetBroadcastAddresses())
                targets.Add(new IPEndPoint(bcast, DiscoveryPort));

            if (IPAddress.TryParse(settings.PhoneIp, out var savedIp) &&
                savedIp.AddressFamily == AddressFamily.InterNetwork)
            {
                targets.Add(new IPEndPoint(savedIp, DiscoveryPort));
            }

            foreach (var ep in targets.DistinctBy(e => e.Address.ToString()))
            {
                try
                {
                    await udp.SendAsync(payload, payload.Length, ep).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore unreachable interface broadcast.
                }
            }

            using var windowCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            windowCts.CancelAfter(450);

            while (!windowCts.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(windowCts.Token).ConfigureAwait(false);
                var text = Encoding.UTF8.GetString(result.Buffer);
                var parsed = ParseStatusJson(text, result.RemoteEndPoint.Address.ToString());
                if (parsed is not null)
                    return parsed;
            }
        }
        catch
        {
            // Ignore timeout/cancel.
        }
        return null;
    }

    private static CompanionDeviceInfo? ParseStatusJson(string jsonText, string fallbackIp)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            if (!root.TryGetProperty("proto", out var protoProp) ||
                protoProp.GetString() != "vpnshare-companion-v1")
            {
                return null;
            }

            var reportedIp = root.TryGetProperty("ip", out var ipProp) ? ipProp.GetString() : null;
            var ip = !string.IsNullOrWhiteSpace(reportedIp) && reportedIp != "0.0.0.0"
                ? reportedIp
                : fallbackIp;

            var name = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? "Android" : "Android";
            var socksPort = root.TryGetProperty("socksPort", out var portProp) ? portProp.GetInt32() : 10880;
            var vpnActive = root.TryGetProperty("vpnActive", out var vpnProp) && vpnProp.GetBoolean();
            var authRequired = root.TryGetProperty("authRequired", out var authProp) && authProp.GetBoolean();

            return new CompanionDeviceInfo
            {
                Name = name,
                Ip = ip,
                SocksPort = socksPort,
                VpnActive = vpnActive,
                AuthRequired = authRequired,
            };
        }
        catch
        {
            return null;
        }
    }

    public async Task<(bool Ok, bool NeedsPin)> VerifySocksAuthAsync(
        string host,
        int port,
        string? pin,
        CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient { NoDelay = true };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(1500);
            await client.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            var stream = client.GetStream();

            var hasPin = !string.IsNullOrEmpty(pin);
            var greeting = hasPin
                ? new byte[] { 0x05, 0x02, 0x00, 0x02 }
                : new byte[] { 0x05, 0x01, 0x00 };
            await stream.WriteAsync(greeting, timeoutCts.Token).ConfigureAwait(false);

            var reply = new byte[2];
            await ReadExactAsync(stream, reply, timeoutCts.Token).ConfigureAwait(false);
            if (reply[0] != 0x05)
                return (false, false);

            if (reply[1] == 0x00)
                return (true, false);

            if (reply[1] == 0x02)
            {
                if (!hasPin)
                    return (false, true);

                var userBytes = Encoding.UTF8.GetBytes("vpnshare");
                var passBytes = Encoding.UTF8.GetBytes(pin!);
                var auth = new byte[3 + userBytes.Length + passBytes.Length];
                auth[0] = 0x01;
                auth[1] = (byte)userBytes.Length;
                Buffer.BlockCopy(userBytes, 0, auth, 2, userBytes.Length);
                auth[2 + userBytes.Length] = (byte)passBytes.Length;
                Buffer.BlockCopy(passBytes, 0, auth, 3 + userBytes.Length, passBytes.Length);

                await stream.WriteAsync(auth, timeoutCts.Token).ConfigureAwait(false);
                var authReply = new byte[2];
                await ReadExactAsync(stream, authReply, timeoutCts.Token).ConfigureAwait(false);
                return authReply[0] == 0x01 && authReply[1] == 0x00
                    ? (true, false)
                    : (false, true);
            }

            return (false, true);
        }
        catch
        {
            return (false, false);
        }
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buf, CancellationToken ct)
    {
        var off = 0;
        while (off < buf.Length)
        {
            var n = await stream.ReadAsync(buf.AsMemory(off), ct).ConfigureAwait(false);
            if (n <= 0)
                throw new EndOfStreamException();
            off += n;
        }
    }

    private static async Task<List<string>> ScanSubnetStatusPortAsync(CancellationToken ct)
    {
        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        var localIps = new HashSet<string>(StringComparer.Ordinal);

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
                continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                var bytes = ua.Address.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254)
                    continue;
                localIps.Add(ua.Address.ToString());
                prefixes.Add($"{bytes[0]}.{bytes[1]}.{bytes[2]}");
            }
        }

        var found = new List<string>();
        var lockObj = new object();
        var tasks = new List<Task>();

        foreach (var prefix in prefixes)
        {
            for (var i = 1; i <= 254; i++)
            {
                var candidate = $"{prefix}.{i}";
                if (localIps.Contains(candidate))
                    continue;

                tasks.Add(Task.Run(async () =>
                {
                    using var tcp = new TcpClient();
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(380);
                    try
                    {
                        await tcp.ConnectAsync(candidate, StatusPort, timeoutCts.Token).ConfigureAwait(false);
                        lock (lockObj) found.Add(candidate);
                    }
                    catch
                    {
                        // Port closed.
                    }
                }, ct));
            }
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
            // Ignore partial cancellations.
        }

        return found;
    }

    private static IEnumerable<IPAddress> GetSubnetBroadcastAddresses()
    {
        var result = new List<IPAddress>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
                continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                var ipBytes = ua.Address.GetAddressBytes();
                if (ipBytes[0] == 169 && ipBytes[1] == 254)
                    continue;

                var maskBytes = ua.IPv4Mask?.GetAddressBytes();
                if (maskBytes is { Length: 4 })
                {
                    var bcast = new byte[4];
                    for (var i = 0; i < 4; i++)
                        bcast[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                    result.Add(new IPAddress(bcast));
                }
            }
        }
        return result;
    }
}
