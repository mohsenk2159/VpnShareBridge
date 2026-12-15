using System.Text.Json;

namespace VpnShareBridge.Services;

public enum ConnectionMode
{
    Auto = 0,
    WifiOnly = 1,
    UsbOnly = 2,
    CompanionOnly = 3,
}

public sealed class AppSettings
{
    public string AdbPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Android", "Sdk", "platform-tools", "adb.exe");

    public string UsbSerial { get; set; } = string.Empty;
    public string PhoneIp { get; set; } = string.Empty;
    public int AdbPort { get; set; } = 5555;
    public int RemoteSocksPort { get; set; } = 1080;
    public bool AutoDetectSocksPort { get; set; } = true;
    public int LocalSocksPort { get; set; } = 10808;
    public int LocalHttpPort { get; set; } = 10809;
    public ConnectionMode Mode { get; set; } = ConnectionMode.Auto;
    public string CompanionPin { get; set; } = string.Empty;
    public bool KeepInTrayOnClose { get; set; } = false;
    public bool AutoStartMonitor { get; set; } = false;
    public string Language { get; set; } = "fa";

    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VpnShareBridge");

    private static string LegacyDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "IranIPBridge");

    private static string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");

    public static AppSettings Load()
    {
        Directory.CreateDirectory(DataDirectory);
        if (!File.Exists(SettingsFilePath))
        {
            var legacySettings = Path.Combine(LegacyDataDirectory, "settings.json");
            if (File.Exists(legacySettings))
            {
                try
                {
                    File.Copy(legacySettings, SettingsFilePath, overwrite: true);
                }
                catch
                {
                    // Fall back to fresh defaults if legacy migration fails.
                }
            }
        }
        if (!File.Exists(SettingsFilePath))
        {
            var fresh = new AppSettings();
            fresh.Save();
            return fresh;
        }

        try
        {
            var json = File.ReadAllText(SettingsFilePath);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDirectory);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(SettingsFilePath, json);
    }

    public string ResolveAdbPath()
    {
        if (!string.IsNullOrWhiteSpace(AdbPath) && File.Exists(AdbPath))
            return AdbPath;

        var exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? Application.ExecutablePath) ?? AppContext.BaseDirectory;
        var portableCandidates = new[]
        {
            Path.Combine(exeDir, "adb.exe"),
            Path.Combine(exeDir, "platform-tools", "adb.exe"),
        };
        foreach (var candidate in portableCandidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        var defaultSdk = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android", "Sdk", "platform-tools", "adb.exe");
        if (File.Exists(defaultSdk))
            return defaultSdk;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), "adb.exe");
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException(Loc.Tr(
            "فایل adb.exe پیدا نشد. لطفاً مسیر ADB را در تنظیمات بررسی کنید.",
            "adb.exe was not found. Install Android Platform-Tools next to the app or add adb to PATH."));
    }
}
