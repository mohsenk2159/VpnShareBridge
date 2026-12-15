using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace VpnShareBridge.Services;

public sealed record MdnsServiceEntry(string InstanceName, string ServiceType, string Ip, int Port);

public sealed class PhoneBridgeStatus
{
    public bool IsDeviceConnected { get; init; }
    public string TransportLabel { get; init; } = Loc.Tr("متصل نیست", "Disconnected");
    public string TargetSerial { get; init; } = string.Empty;
    public string? PhoneIp { get; init; }
    public string? ActiveVpnPackage { get; init; }
    public int? ActiveSocksPort { get; init; }
    public bool IsPhoneVpnActive { get; init; }
    public bool IsSocksPortOpen { get; init; }
    public bool UsedFallbackRelay { get; init; }
    public string? WarningMessage { get; init; }
}

public sealed class AdbBridgeService
{
    private const int FallbackRelayPort = 10899;
    private const string RemoteJarPath = "/data/local/tmp/vpnshare_socks.jar";
    private const string RemotePidPath = "/data/local/tmp/vpnshare_socks.pid";
    private static readonly int[] PreferredSocksPorts = [1080, 10808, 10800, 2080, 7890, 7891, 1081, 1088];

    private bool _tcpIpPreparedThisSession;
    private string? _cachedTarget;
    private string? _cachedVpnPkg;
    private int? _cachedRemotePort;
    private bool _usedFallbackRelay;

    public async Task<PhoneBridgeStatus> EnsureConnectedAndForwardedAsync(AppSettings settings, CancellationToken ct)
    {
        var adbPath = settings.ResolveAdbPath();
        var devices = await GetDevicesAsync(adbPath, ct).ConfigureAwait(false);

        var usbSerial = FindUsbDevice(devices, settings.UsbSerial);
        var wifiTarget = $"{settings.PhoneIp}:{settings.AdbPort}";
        string? chosenTarget = null;
        string transportLabel = Loc.Tr("متصل نیست", "Disconnected");

        if (settings.Mode == ConnectionMode.UsbOnly)
        {
            if (usbSerial is not null)
            {
                chosenTarget = usbSerial;
                transportLabel = Loc.Tr($"کابل USB ({usbSerial})", $"USB ({usbSerial})");
            }
        }
        else if (settings.Mode == ConnectionMode.WifiOnly)
        {
            chosenTarget = await DiscoverWifiTargetAsync(adbPath, settings, devices, ct).ConfigureAwait(false);
            if (chosenTarget is null && usbSerial is not null)
            {
                var updatedIp = await PrepareWifiFromUsbAsync(adbPath, usbSerial, settings, ct).ConfigureAwait(false);
                if (updatedIp is not null)
                {
                    wifiTarget = $"{updatedIp}:{settings.AdbPort}";
                    chosenTarget = await TryConnectWifiAsync(adbPath, wifiTarget, await GetDevicesAsync(adbPath, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                }
            }

            if (chosenTarget is not null)
                transportLabel = Loc.Tr($"بی‌سیم Wi-Fi ({chosenTarget})", $"Wi-Fi ({chosenTarget})");
        }
        else
        {
            if (usbSerial is not null)
            {
                var detectedIp = await DetectPhoneWifiIpAsync(adbPath, usbSerial, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(detectedIp) && detectedIp != settings.PhoneIp)
                {
                    settings.PhoneIp = detectedIp;
                    settings.Save();
                    wifiTarget = $"{detectedIp}:{settings.AdbPort}";
                }

                if (!_tcpIpPreparedThisSession && settings.AdbPort == 5555)
                {
                    _tcpIpPreparedThisSession = true;
                    var existingWifi = await DiscoverWifiTargetAsync(adbPath, settings, devices, ct).ConfigureAwait(false);
                    if (existingWifi is null)
                    {
                        await PrepareWifiFromUsbAsync(adbPath, usbSerial, settings, ct).ConfigureAwait(false);
                        devices = await GetDevicesAsync(adbPath, ct).ConfigureAwait(false);
                        usbSerial = FindUsbDevice(devices, settings.UsbSerial);
                    }
                }

                if (usbSerial is not null)
                {
                    chosenTarget = usbSerial;
                    transportLabel = Loc.Tr($"خودکار / USB ({usbSerial})", $"Auto / USB ({usbSerial})");
                }
            }

            if (chosenTarget is null)
            {
                chosenTarget = await DiscoverWifiTargetAsync(adbPath, settings, devices, ct).ConfigureAwait(false);
                if (chosenTarget is not null)
                    transportLabel = Loc.Tr($"خودکار / Wi-Fi ({chosenTarget})", $"Auto / Wi-Fi ({chosenTarget})");
            }
        }

        if (chosenTarget is null)
        {
            _cachedRemotePort = null;
            _cachedVpnPkg = null;
            _usedFallbackRelay = false;
            var msg = settings.Mode == ConnectionMode.UsbOnly
                ? Loc.Tr("گوشی از طریق کابل USB پیدا نشد. کابل و USB Debugging را بررسی کنید.", "Phone not found over USB. Check your cable and USB Debugging.")
                : string.IsNullOrWhiteSpace(settings.PhoneIp)
                    ? Loc.Tr("گوشی در شبکه پیدا نشد. کابل USB را وصل کنید یا با «اتصال بی‌سیم (QR / کد ۶ رقمی)» جفت‌سازی کنید.", "Phone not found on the network. Connect via USB or use Wireless Pairing (QR / PIN).")
                    : Loc.Tr($"گوشی روی {wifiTarget} پیدا نشد. مطمئن شوید هر دو به یک وای‌فای وصل هستند (در صورت ریست شدن گوشی، یک بار کابل USB را وصل کنید).", $"Phone not found at {wifiTarget}. Ensure both devices share the same Wi-Fi (or plug USB in once after reboot).");
            throw new InvalidOperationException(msg);
        }

        var probe = await InspectPhoneVpnAsync(adbPath, chosenTarget, ct).ConfigureAwait(false);
        if (!probe.IsTunUp)
        {
            if (_usedFallbackRelay)
            {
                await StopFallbackRelayAsync(adbPath, chosenTarget, ct).ConfigureAwait(false);
                _usedFallbackRelay = false;
            }
            _cachedRemotePort = null;
            _cachedVpnPkg = null;
            return new PhoneBridgeStatus
            {
                IsDeviceConnected = true,
                TransportLabel = transportLabel,
                TargetSerial = chosenTarget,
                PhoneIp = settings.PhoneIp,
                ActiveVpnPackage = probe.PackageName,
                IsPhoneVpnActive = false,
                IsSocksPortOpen = false,
                WarningMessage = Loc.Tr(
                    "هیچ VPN فعالی روی گوشی پیدا نشد (در انتظار روشن شدن VPN).",
                    "No active VPN detected on the phone (waiting for VPN to start)."),
            };
        }

        if (_cachedVpnPkg != probe.PackageName)
        {
            _cachedRemotePort = null;
        }

        int? resolvedPort = null;
        var usedFallback = false;

        if (!settings.AutoDetectSocksPort)
        {
            if (probe.ListeningPorts.Any(p => p.Port == settings.RemoteSocksPort))
            {
                await EnsurePortForwardAsync(adbPath, chosenTarget, settings.LocalSocksPort, settings.RemoteSocksPort, ct).ConfigureAwait(false);
                if (await ProbeSocks5Async(settings.LocalSocksPort, ct).ConfigureAwait(false))
                    resolvedPort = settings.RemoteSocksPort;
            }
        }
        else
        {
            // Reuse cached port for the same target/package when still listening.
            if (_cachedTarget == chosenTarget &&
                _cachedVpnPkg == probe.PackageName &&
                _cachedRemotePort is int cached &&
                ((cached == FallbackRelayPort && probe.IsFallbackRelayListening) ||
                 probe.ListeningPorts.Any(p => p.Port == cached)))
            {
                await EnsurePortForwardAsync(adbPath, chosenTarget, settings.LocalSocksPort, cached, ct).ConfigureAwait(false);
                if (await ProbeSocks5Async(settings.LocalSocksPort, ct).ConfigureAwait(false))
                {
                    resolvedPort = cached;
                    usedFallback = cached == FallbackRelayPort;
                }
            }

            if (resolvedPort is null)
            {
                var candidates = BuildCandidatePorts(probe, settings.RemoteSocksPort);
                foreach (var candidate in candidates)
                {
                    await EnsurePortForwardAsync(adbPath, chosenTarget, settings.LocalSocksPort, candidate, ct).ConfigureAwait(false);
                    if (await ProbeSocks5Async(settings.LocalSocksPort, ct).ConfigureAwait(false))
                    {
                        resolvedPort = candidate;
                        _cachedTarget = chosenTarget;
                        _cachedVpnPkg = probe.PackageName;
                        _cachedRemotePort = candidate;
                        if (settings.RemoteSocksPort != candidate)
                        {
                            settings.RemoteSocksPort = candidate;
                            settings.Save();
                        }
                        break;
                    }
                }
            }

            if (resolvedPort is not null && !usedFallback && _usedFallbackRelay)
            {
                await StopFallbackRelayAsync(adbPath, chosenTarget, ct).ConfigureAwait(false);
                _usedFallbackRelay = false;
            }

            if (resolvedPort is null)
            {
                var started = await EnsureFallbackRelayAsync(adbPath, chosenTarget, settings.LocalSocksPort, probe, ct).ConfigureAwait(false);
                if (started)
                {
                    resolvedPort = FallbackRelayPort;
                    usedFallback = true;
                    _usedFallbackRelay = true;
                    _cachedTarget = chosenTarget;
                    _cachedVpnPkg = probe.PackageName;
                    _cachedRemotePort = FallbackRelayPort;
                }
            }
        }

        if (resolvedPort is null)
        {
            _cachedRemotePort = null;
            var appDisplay = FormatPackageDisplayName(probe.PackageName);
            return new PhoneBridgeStatus
            {
                IsDeviceConnected = true,
                TransportLabel = transportLabel,
                TargetSerial = chosenTarget,
                PhoneIp = settings.PhoneIp,
                ActiveVpnPackage = probe.PackageName,
                IsPhoneVpnActive = true,
                IsSocksPortOpen = false,
                WarningMessage = Loc.Tr(
                    $"VPN «{appDisplay}» روی گوشی فعال است، ولی پورت محلی SOCKS5 یا رله داخلی آماده نشد.",
                    $"VPN \"{appDisplay}\" is active on the phone, but neither a local SOCKS5 port nor the built-in relay is ready."),
            };
        }

        return new PhoneBridgeStatus
        {
            IsDeviceConnected = true,
            TransportLabel = transportLabel,
            TargetSerial = chosenTarget,
            PhoneIp = settings.PhoneIp,
            ActiveVpnPackage = probe.PackageName,
            ActiveSocksPort = resolvedPort,
            IsPhoneVpnActive = true,
            IsSocksPortOpen = true,
            UsedFallbackRelay = usedFallback,
        };
    }

    public static string FormatPackageDisplayName(string? packageName) => packageName switch
    {
        "com.everythingStudio.parsVpn" => "Iran IP Connect",
        "com.MahsaNet.MahsaNG" => "MahsaNG",
        "com.tailscale.ipn" => "Tailscale",
        "com.wireguard.android" => "WireGuard",
        "com.v2ray.ang" => "v2rayNG",
        "com.iranip.vpn" => "IranIP VPN",
        "app.hiddify.com" => "Hiddify",
        null or "" => Loc.Tr("VPN گوشی", "Phone VPN"),
        _ => packageName,
    };

    public async Task<List<MdnsServiceEntry>> GetMdnsServicesAsync(AppSettings settings, CancellationToken ct)
    {
        var adbPath = settings.ResolveAdbPath();
        // Ensure ADB server (and its mDNS discovery daemon) is running.
        await RunAdbAsync(adbPath, ["start-server"], 5000, ct).ConfigureAwait(false);
        var res = await RunAdbAsync(adbPath, ["mdns", "services"], 4000, ct).ConfigureAwait(false);
        var list = new List<MdnsServiceEntry>();
        if (res.ExitCode != 0)
            return list;

        foreach (var raw in res.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of", StringComparison.OrdinalIgnoreCase))
                continue;

            var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
                parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
                continue;

            var instance = parts[0].Trim();
            var serviceType = parts[1].Trim();
            var endpoint = parts[2].Trim();
            if (TrySplitHostPort(endpoint, out var ip, out var port))
                list.Add(new MdnsServiceEntry(instance, serviceType, ip, port));
        }

        return list;
    }

    public async Task<string> PairWirelessAsync(AppSettings settings, string ip, int pairPort, string pairingCode, CancellationToken ct)
    {
        var adbPath = settings.ResolveAdbPath();
        await RunAdbAsync(adbPath, ["start-server"], 5000, ct).ConfigureAwait(false);

        var pairEndpoint = $"{ip}:{pairPort}";
        var pairRes = await RunAdbAsync(adbPath, ["pair", pairEndpoint, pairingCode.Trim()], 12000, ct).ConfigureAwait(false);
        var combined = $"{pairRes.Stdout}\n{pairRes.Stderr}".Trim();

        if (pairRes.ExitCode != 0 || !combined.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(combined)
                    ? Loc.Tr("جفت‌سازی بی‌سیم با گوشی ناموفق بود.", "Wireless pairing with phone failed.")
                    : Loc.Tr($"جفت‌سازی ناموفق بود: {combined}", $"Pairing failed: {combined}"));
        }

        // Wait briefly for Android to publish _adb-tls-connect._tcp after pairing.
        string? connectedTarget = null;
        for (var i = 0; i < 12; i++)
        {
            var services = await GetMdnsServicesAsync(settings, ct).ConfigureAwait(false);
            var connectSvc = services
                .Where(s => s.ServiceType.StartsWith("_adb-tls-connect", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => string.Equals(s.Ip, ip, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

            if (connectSvc is not null)
            {
                var devices = await GetDevicesAsync(adbPath, ct).ConfigureAwait(false);
                var candidate = $"{connectSvc.Ip}:{connectSvc.Port}";
                connectedTarget = await TryConnectWifiAsync(adbPath, candidate, devices, ct).ConfigureAwait(false);
                if (connectedTarget is not null)
                {
                    settings.PhoneIp = connectSvc.Ip;
                    settings.AdbPort = connectSvc.Port;
                    settings.Save();
                    return connectedTarget;
                }
            }

            await Task.Delay(450, ct).ConfigureAwait(false);
        }

        // Pairing succeeded even if connect service took slightly longer; save the phone IP.
        settings.PhoneIp = ip;
        settings.Save();
        return pairEndpoint;
    }

    private async Task<string?> DiscoverWifiTargetAsync(
        string adbPath,
        AppSettings settings,
        Dictionary<string, string> devices,
        CancellationToken ct)
    {
        // 1. Reuse any already-connected wireless ADB transport.
        foreach (var (serial, state) in devices)
        {
            if (state == "device" && serial.Contains(':') && TrySplitHostPort(serial, out var ip, out var port))
            {
                SaveDiscoveredEndpointIfChanged(settings, ip, port);
                return serial;
            }
        }

        // 2. Discover via mDNS (_adb-tls-connect._tcp for Wireless Debugging, then _adb._tcp for tcpip 5555).
        var mdns = await GetMdnsServicesAsync(settings, ct).ConfigureAwait(false);
        var orderedMdns = mdns
            .Where(s => s.ServiceType.StartsWith("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) ||
                        s.ServiceType.StartsWith("_adb._tcp", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.ServiceType.StartsWith("_adb-tls-connect", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => string.Equals(s.Ip, settings.PhoneIp, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var entry in orderedMdns)
        {
            var endpoint = $"{entry.Ip}:{entry.Port}";
            var connected = await TryConnectWifiAsync(adbPath, endpoint, devices, ct).ConfigureAwait(false);
            if (connected is not null)
            {
                SaveDiscoveredEndpointIfChanged(settings, entry.Ip, entry.Port);
                return connected;
            }
        }

        // 3. Fallback to saved PhoneIp:AdbPort.
        if (!string.IsNullOrWhiteSpace(settings.PhoneIp))
        {
            var savedTarget = $"{settings.PhoneIp}:{settings.AdbPort}";
            var savedConnected = await TryConnectWifiAsync(adbPath, savedTarget, devices, ct).ConfigureAwait(false);
            if (savedConnected is not null)
                return savedConnected;
        }

        // 4. Fast parallel subnet scan on port 5555 if phone DHCP IP changed under tcpip 5555 mode.
        var openHosts = await ScanSubnetPort5555Async(ct).ConfigureAwait(false);
        foreach (var host in openHosts)
        {
            var endpoint = $"{host}:5555";
            var connected = await TryConnectWifiAsync(adbPath, endpoint, devices, ct).ConfigureAwait(false);
            if (connected is not null)
            {
                SaveDiscoveredEndpointIfChanged(settings, host, 5555);
                return connected;
            }
        }

        return null;
    }

    private static void SaveDiscoveredEndpointIfChanged(AppSettings settings, string ip, int port)
    {
        if (!string.Equals(settings.PhoneIp, ip, StringComparison.OrdinalIgnoreCase) || settings.AdbPort != port)
        {
            settings.PhoneIp = ip;
            settings.AdbPort = port;
            settings.Save();
        }
    }

    private static bool TrySplitHostPort(string endpoint, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        var clean = endpoint.Trim();
        if (clean.StartsWith('['))
        {
            var end = clean.IndexOf(']');
            if (end <= 1 || end + 2 >= clean.Length || clean[end + 1] != ':')
                return false;
            host = clean[1..end];
            return int.TryParse(clean[(end + 2)..], out port) && port is > 0 and <= 65535;
        }

        var colon = clean.LastIndexOf(':');
        if (colon <= 0)
            return false;
        host = clean[..colon];
        return IPAddress.TryParse(host, out _) && int.TryParse(clean[(colon + 1)..], out port) && port is > 0 and <= 65535;
    }

    private static async Task<List<string>> ScanSubnetPort5555Async(CancellationToken ct)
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
                        await tcp.ConnectAsync(candidate, 5555, timeoutCts.Token).ConfigureAwait(false);
                        lock (lockObj) found.Add(candidate);
                    }
                    catch
                    {
                        // Port closed or filtered.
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

    public async Task<string> InstallCompanionApkAsync(AppSettings settings, string apkPath, CancellationToken ct)
    {
        if (!File.Exists(apkPath))
            throw new FileNotFoundException(Loc.Tr($"فایل APK پیدا نشد: {apkPath}", $"APK file not found: {apkPath}"));

        var adbPath = settings.ResolveAdbPath();
        var devices = await GetDevicesAsync(adbPath, ct).ConfigureAwait(false);
        var target = FindUsbDevice(devices, settings.UsbSerial)
            ?? devices.FirstOrDefault(d => d.Value == "device").Key
            ?? throw new InvalidOperationException(Loc.Tr(
                "هیچ گوشی متصلی با ADB پیدا نشد. ابتدا کابل USB را وصل کنید یا جفت‌سازی بی‌سیم را انجام دهید.",
                "No ADB-connected phone found. Connect via USB cable or pair wirelessly first."));

        var res = await RunAdbAsync(adbPath, ["-s", target, "install", "-r", apkPath], 30000, ct).ConfigureAwait(false);
        var combined = $"{res.Stdout}\n{res.Stderr}".Trim();
        if (res.ExitCode != 0 || !combined.Contains("Success", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Loc.Tr($"نصب ناموفق بود: {combined}", $"APK install failed: {combined}"));

        return target;
    }

    public async Task<string?> PrepareWifiNowAsync(AppSettings settings, CancellationToken ct)
    {
        var adbPath = settings.ResolveAdbPath();
        var devices = await GetDevicesAsync(adbPath, ct).ConfigureAwait(false);
        var usbSerial = FindUsbDevice(devices, settings.UsbSerial)
            ?? throw new InvalidOperationException(Loc.Tr(
                "برای فعال‌سازی حالت بی‌سیم، ابتدا گوشی را با کابل USB وصل کنید.",
                "Connect the phone with a USB cable first to enable wireless mode."));

        var ip = await PrepareWifiFromUsbAsync(adbPath, usbSerial, settings, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(Loc.Tr(
                "آدرس IP وای‌فای گوشی خوانده نشد. آیا وای‌فای گوشی وصل است؟",
                "Could not detect the phone's Wi-Fi IP address. Is Wi-Fi connected?"));

        var wifiTarget = $"{ip}:{settings.AdbPort}";
        var connected = await TryConnectWifiAsync(adbPath, wifiTarget, await GetDevicesAsync(adbPath, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        if (connected is null)
            throw new InvalidOperationException(Loc.Tr($"اتصال به {wifiTarget} برقرار نشد.", $"Could not connect to {wifiTarget}."));

        _tcpIpPreparedThisSession = true;
        return ip;
    }

    public async Task RemoveForwardsAsync(AppSettings settings)
    {
        _cachedRemotePort = null;
        _usedFallbackRelay = false;
        try
        {
            var adbPath = settings.ResolveAdbPath();
            var devices = await GetDevicesAsync(adbPath, CancellationToken.None).ConfigureAwait(false);
            foreach (var (serial, state) in devices)
            {
                if (state == "device")
                {
                    await StopFallbackRelayAsync(adbPath, serial, CancellationToken.None).ConfigureAwait(false);
                    await RunAdbAsync(adbPath, ["-s", serial, "forward", "--remove", $"tcp:{settings.LocalSocksPort}"], 3000, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static async Task<bool> EnsureFallbackRelayAsync(
        string adbPath,
        string targetSerial,
        int localSocksPort,
        PhoneVpnProbe probe,
        CancellationToken ct)
    {
        if (probe.IsFallbackRelayListening)
        {
            await EnsurePortForwardAsync(adbPath, targetSerial, localSocksPort, FallbackRelayPort, ct).ConfigureAwait(false);
            if (await ProbeSocks5Async(localSocksPort, ct).ConfigureAwait(false))
                return true;
        }

        var localJar = ExtractEmbeddedRelayJar();
        var jarSize = new FileInfo(localJar).Length;
        var statRes = await RunAdbAsync(adbPath, ["-s", targetSerial, "shell", $"stat -c %s {RemoteJarPath} 2>/dev/null || true"], 4000, ct).ConfigureAwait(false);
        if (!long.TryParse(statRes.Stdout.Trim(), out var remoteSize) || remoteSize != jarSize)
        {
            var pushRes = await RunAdbAsync(adbPath, ["-s", targetSerial, "push", localJar, RemoteJarPath], 8000, ct).ConfigureAwait(false);
            if (pushRes.ExitCode != 0)
                return false;
        }

        await StopFallbackRelayAsync(adbPath, targetSerial, ct).ConfigureAwait(false);

        var startCmd =
            $"nohup dalvikvm -cp {RemoteJarPath} MobileSocks {FallbackRelayPort} >/dev/null 2>&1 </dev/null & " +
            $"echo $! > {RemotePidPath}";
        await RunAdbAsync(adbPath, ["-s", targetSerial, "shell", startCmd], 5000, ct).ConfigureAwait(false);

        await EnsurePortForwardAsync(adbPath, targetSerial, localSocksPort, FallbackRelayPort, ct).ConfigureAwait(false);
        for (var i = 0; i < 10; i++)
        {
            if (await ProbeSocks5Async(localSocksPort, ct).ConfigureAwait(false))
                return true;
            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        return false;
    }

    private static async Task StopFallbackRelayAsync(string adbPath, string targetSerial, CancellationToken ct)
    {
        var cmd =
            $"if [ -f {RemotePidPath} ]; then kill $(cat {RemotePidPath}) 2>/dev/null || true; rm -f {RemotePidPath}; fi";
        await RunAdbAsync(adbPath, ["-s", targetSerial, "shell", cmd], 3000, ct).ConfigureAwait(false);
    }

    private static string ExtractEmbeddedRelayJar()
    {
        Directory.CreateDirectory(AppSettings.DataDirectory);
        var outPath = Path.Combine(AppSettings.DataDirectory, "vpnshare_socks.jar");
        using var stream = typeof(AdbBridgeService).Assembly.GetManifestResourceStream("VpnShareBridge.Assets.vpnshare_socks.jar")
            ?? throw new InvalidOperationException("Embedded vpnshare_socks.jar resource not found.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var bytes = ms.ToArray();

        if (!File.Exists(outPath) || new FileInfo(outPath).Length != bytes.Length)
            File.WriteAllBytes(outPath, bytes);

        return outPath;
    }

    private sealed record ListeningSocket(int Port, int Uid);

    private sealed class PhoneVpnProbe
    {
        public string? PackageName { get; init; }
        public int? VpnUid { get; init; }
        public bool IsTunUp { get; init; }
        public bool IsFallbackRelayListening { get; init; }
        public List<ListeningSocket> ListeningPorts { get; init; } = [];
    }

    private static async Task<PhoneVpnProbe> InspectPhoneVpnAsync(string adbPath, string targetSerial, CancellationToken ct)
    {
        const string cmd =
            "pkg=$(dumpsys vpn_management | grep -m1 '^  0:' | awk '{print $2}'); " +
            "uid=''; " +
            "if [ -n \"$pkg\" ]; then uid=$(pm list packages -U \"$pkg\" | sed -n 's/.*uid://p' | head -n1); fi; " +
            "echo \"PKG=$pkg\"; echo \"UID=$uid\"; " +
            "ip -o addr show 2>/dev/null | grep -E ' (tun|ppp|wg)[0-9]* ' || true; " +
            "cat /proc/net/tcp /proc/net/tcp6 2>/dev/null | grep ' 0A ' || true";

        var res = await RunAdbAsync(adbPath, ["-s", targetSerial, "shell", cmd], 5000, ct).ConfigureAwait(false);
        if (res.ExitCode != 0)
            return new PhoneVpnProbe();

        string? pkg = null;
        int? vpnUid = null;
        var tunUp = false;
        var fallbackListening = false;
        var sockets = new List<ListeningSocket>();
        var seenPorts = new HashSet<int>();

        foreach (var raw in res.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.StartsWith("PKG=", StringComparison.Ordinal))
            {
                var v = line[4..].Trim();
                if (!string.IsNullOrEmpty(v)) pkg = v;
                continue;
            }
            if (line.StartsWith("UID=", StringComparison.Ordinal))
            {
                if (int.TryParse(line[4..].Trim(), out var parsedUid))
                    vpnUid = parsedUid;
                continue;
            }
            if (line.Contains(" tun", StringComparison.Ordinal) ||
                line.Contains(" ppp", StringComparison.Ordinal) ||
                line.Contains(" wg", StringComparison.Ordinal))
            {
                if (line.Contains(" inet ", StringComparison.Ordinal) || line.Contains(" inet6 ", StringComparison.Ordinal))
                {
                    tunUp = true;
                    continue;
                }
            }

            // Parse /proc/net/tcp & /proc/net/tcp6 line:
            // sl local_address rem_address st tx:rx tr:when retrnsmt uid ...
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 8 || parts[3] != "0A")
                continue;

            var colon = parts[1].LastIndexOf(':');
            if (colon <= 0) continue;
            if (!int.TryParse(parts[1][(colon + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var port))
                continue;
            if (!int.TryParse(parts[7], out var uid))
                continue;

            // Ignore ADB TCP daemon port (5555) and our own fallback relay port when discovering native VPN ports.
            if (port == 5555)
                continue;
            if (port == FallbackRelayPort)
            {
                fallbackListening = true;
                continue;
            }

            if (seenPorts.Add(port))
                sockets.Add(new ListeningSocket(port, uid));
        }

        return new PhoneVpnProbe
        {
            PackageName = pkg,
            VpnUid = vpnUid,
            IsTunUp = tunUp,
            IsFallbackRelayListening = fallbackListening,
            ListeningPorts = sockets,
        };
    }

    private static List<int> BuildCandidatePorts(PhoneVpnProbe probe, int lastKnownPort)
    {
        var ordered = new List<int>();
        void AddUnique(int port)
        {
            if (port > 0 && !ordered.Contains(port))
                ordered.Add(port);
        }

        // 1. Prefer ports owned by the active VPN UID, prioritizing last known and standard SOCKS ports.
        if (probe.VpnUid is int vpnUid)
        {
            var vpnPorts = probe.ListeningPorts.Where(s => s.Uid == vpnUid).Select(s => s.Port).ToList();
            if (lastKnownPort != FallbackRelayPort && vpnPorts.Contains(lastKnownPort))
                AddUnique(lastKnownPort);
            foreach (var pref in PreferredSocksPorts)
                if (vpnPorts.Contains(pref))
                    AddUnique(pref);
            foreach (var p in vpnPorts)
                AddUnique(p);
        }

        // 2. Fallback: well-known SOCKS5 ports from any listening process (e.g. Every Proxy or separate daemon).
        var allPorts = probe.ListeningPorts.Select(s => s.Port).ToList();
        if (lastKnownPort != FallbackRelayPort && allPorts.Contains(lastKnownPort))
            AddUnique(lastKnownPort);
        foreach (var pref in PreferredSocksPorts)
            if (allPorts.Contains(pref))
                AddUnique(pref);

        return ordered;
    }

    private static async Task<bool> ProbeSocks5Async(int localPort, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient { NoDelay = true };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(900);
            await client.ConnectAsync(IPAddress.Loopback, localPort, timeoutCts.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, timeoutCts.Token).ConfigureAwait(false);
            var resp = new byte[2];
            var read = 0;
            while (read < 2)
            {
                var n = await stream.ReadAsync(resp.AsMemory(read), timeoutCts.Token).ConfigureAwait(false);
                if (n <= 0) return false;
                read += n;
            }
            return resp[0] == 0x05 && resp[1] == 0x00;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindUsbDevice(Dictionary<string, string> devices, string preferredSerial)
    {
        if (!string.IsNullOrWhiteSpace(preferredSerial) &&
            devices.TryGetValue(preferredSerial, out var prefState) &&
            prefState == "device")
        {
            return preferredSerial;
        }

        foreach (var (serial, state) in devices)
        {
            if (state == "device" && !serial.Contains(':'))
                return serial;
        }

        return null;
    }

    private static async Task<string?> TryConnectWifiAsync(
        string adbPath,
        string wifiTarget,
        Dictionary<string, string> devices,
        CancellationToken ct)
    {
        if (devices.TryGetValue(wifiTarget, out var existingState))
        {
            if (existingState == "device")
                return wifiTarget;

            if (existingState is "offline" or "authorizing")
                await RunAdbAsync(adbPath, ["disconnect", wifiTarget], 3000, ct).ConfigureAwait(false);
        }

        await RunAdbAsync(adbPath, ["connect", wifiTarget], 4500, ct).ConfigureAwait(false);
        var updated = await GetDevicesAsync(adbPath, ct).ConfigureAwait(false);
        return updated.TryGetValue(wifiTarget, out var newState) && newState == "device"
            ? wifiTarget
            : null;
    }

    private static async Task<string?> PrepareWifiFromUsbAsync(
        string adbPath,
        string usbSerial,
        AppSettings settings,
        CancellationToken ct)
    {
        var ip = await DetectPhoneWifiIpAsync(adbPath, usbSerial, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(ip) && ip != settings.PhoneIp)
        {
            settings.PhoneIp = ip;
            settings.Save();
        }

        await RunAdbAsync(adbPath, ["-s", usbSerial, "tcpip", settings.AdbPort.ToString()], 8000, ct).ConfigureAwait(false);
        await Task.Delay(1500, ct).ConfigureAwait(false);
        return ip ?? settings.PhoneIp;
    }

    private static async Task<string?> DetectPhoneWifiIpAsync(string adbPath, string serial, CancellationToken ct)
    {
        var res = await RunAdbAsync(adbPath, ["-s", serial, "shell", "ip", "-4", "addr", "show", "wlan0"], 4000, ct).ConfigureAwait(false);
        if (res.ExitCode != 0)
            return null;

        foreach (var token in res.Stdout.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var slash = token.IndexOf('/');
            if (slash <= 0) continue;
            var candidate = token[..slash];
            if (IPAddress.TryParse(candidate, out var addr) && addr.AddressFamily == AddressFamily.InterNetwork)
                return candidate;
        }

        return null;
    }

    private static async Task EnsurePortForwardAsync(
        string adbPath,
        string targetSerial,
        int localPort,
        int remotePort,
        CancellationToken ct)
    {
        var listRes = await RunAdbAsync(adbPath, ["-s", targetSerial, "forward", "--list"], 4000, ct).ConfigureAwait(false);
        var expectedLocal = $"tcp:{localPort}";
        var expectedRemote = $"tcp:{remotePort}";

        if (listRes.ExitCode == 0)
        {
            foreach (var line in listRes.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 && parts[0] == targetSerial && parts[1] == expectedLocal && parts[2] == expectedRemote)
                    return;
            }
        }

        var allDevices = await GetDevicesAsync(adbPath, ct).ConfigureAwait(false);
        foreach (var (serial, state) in allDevices)
        {
            if (state == "device")
                await RunAdbAsync(adbPath, ["-s", serial, "forward", "--remove", expectedLocal], 3000, ct).ConfigureAwait(false);
        }

        var fwdRes = await RunAdbAsync(adbPath, ["-s", targetSerial, "forward", expectedLocal, expectedRemote], 5000, ct).ConfigureAwait(false);
        if (fwdRes.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(fwdRes.Stderr) ? fwdRes.Stdout : fwdRes.Stderr;
            throw new InvalidOperationException(Loc.Tr(
                $"خطا در ایجاد تونل ADB روی {targetSerial}: {detail.Trim()}",
                $"Failed to forward ADB port on {targetSerial}: {detail.Trim()}"));
        }
    }

    private static async Task<Dictionary<string, string>> GetDevicesAsync(string adbPath, CancellationToken ct)
    {
        var res = await RunAdbAsync(adbPath, ["devices"], 5000, ct).ConfigureAwait(false);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in res.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*'))
                continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                map[parts[0]] = parts[1];
        }
        return map;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAdbAsync(
        string adbPath,
        IEnumerable<string> args,
        int timeoutMs,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = adbPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException(Loc.Tr("اجرای adb.exe ناموفق بود.", "Failed to launch adb.exe."));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return (proc.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore kill errors.
            }

            if (ct.IsCancellationRequested)
                throw;

            return (-1, string.Empty, "ADB command timed out.");
        }
    }
}
