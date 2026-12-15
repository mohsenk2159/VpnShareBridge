using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace VpnShareBridge.Services;

public sealed class WindowsProxyBackup
{
    public int ProxyEnable { get; set; }
    public string? ProxyServer { get; set; }
    public string? ProxyOverride { get; set; }
    public string? AutoConfigURL { get; set; }
}

public static class WindowsProxyManager
{
    private const string InternetSettingsSubKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int InternetOptionRefresh = 37;
    private const int InternetOptionSettingsChanged = 39;

    public const string DefaultProxyOverride =
        "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;" +
        "172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;" +
        "172.30.*;172.31.*;192.168.*;<local>";

    private static string BackupFilePath => Path.Combine(AppSettings.DataDirectory, "proxy_backup.json");

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    public static void NotifyWinInetChanged()
    {
        InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
        InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
    }

    public static WindowsProxyBackup ReadCurrent()
    {
        using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsSubKey, writable: false);
        if (key is null)
            return new WindowsProxyBackup();

        return new WindowsProxyBackup
        {
            ProxyEnable = Convert.ToInt32(key.GetValue("ProxyEnable", 0)),
            ProxyServer = key.GetValue("ProxyServer") as string,
            ProxyOverride = key.GetValue("ProxyOverride") as string,
            AutoConfigURL = key.GetValue("AutoConfigURL") as string,
        };
    }

    public static void Enable(int httpPort)
    {
        Directory.CreateDirectory(AppSettings.DataDirectory);
        var proxyTarget = $"127.0.0.1:{httpPort}";

        if (!File.Exists(BackupFilePath))
        {
            var current = ReadCurrent();
            // Never record our own proxy endpoint as the pre-existing user state.
            if (string.Equals(current.ProxyServer, proxyTarget, StringComparison.OrdinalIgnoreCase))
            {
                current = new WindowsProxyBackup { ProxyEnable = 0 };
            }

            File.WriteAllText(BackupFilePath, JsonSerializer.Serialize(current, new JsonSerializerOptions { WriteIndented = true }));
        }

        Apply(new WindowsProxyBackup
        {
            ProxyEnable = 1,
            ProxyServer = proxyTarget,
            ProxyOverride = DefaultProxyOverride,
            AutoConfigURL = null,
        });
    }

    public static void Restore(int? httpPort = null)
    {
        WindowsProxyBackup? backup = null;
        if (File.Exists(BackupFilePath))
        {
            try
            {
                backup = JsonSerializer.Deserialize<WindowsProxyBackup>(File.ReadAllText(BackupFilePath));
            }
            catch
            {
                backup = null;
            }

            try
            {
                File.Delete(BackupFilePath);
            }
            catch
            {
                // Ignore deletion failure; registry will still be restored.
            }
        }

        if (backup is not null)
        {
            Apply(backup);
            return;
        }

        var current = ReadCurrent();
        if (httpPort is null || string.Equals(current.ProxyServer, $"127.0.0.1:{httpPort}", StringComparison.OrdinalIgnoreCase))
        {
            Apply(new WindowsProxyBackup { ProxyEnable = 0 });
        }
    }

    public static bool IsEnabledFor(int httpPort)
    {
        var current = ReadCurrent();
        return current.ProxyEnable == 1 &&
               string.Equals(current.ProxyServer, $"127.0.0.1:{httpPort}", StringComparison.OrdinalIgnoreCase);
    }

    public static bool RecoverIfLeftover(int httpPort)
    {
        var current = ReadCurrent();
        var expected = $"127.0.0.1:{httpPort}";
        if (File.Exists(BackupFilePath) ||
            (current.ProxyEnable == 1 && string.Equals(current.ProxyServer, expected, StringComparison.OrdinalIgnoreCase)))
        {
            Restore(httpPort);
            return true;
        }
        return false;
    }

    private static void Apply(WindowsProxyBackup state)
    {
        using var key = Registry.CurrentUser.CreateSubKey(InternetSettingsSubKey, writable: true)
            ?? throw new InvalidOperationException(Loc.Tr(
                "دسترسی به تنظیمات پراکسی ویندوز در رجیستری امکان‌پذیر نبود.",
                "Could not access Windows proxy settings in the user registry."));

        key.SetValue("ProxyEnable", state.ProxyEnable, RegistryValueKind.DWord);
        SetOrDeleteString(key, "ProxyServer", state.ProxyServer);
        SetOrDeleteString(key, "ProxyOverride", state.ProxyOverride);
        SetOrDeleteString(key, "AutoConfigURL", state.AutoConfigURL);
        NotifyWinInetChanged();
    }

    private static void SetOrDeleteString(RegistryKey key, string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
            key.DeleteValue(name, throwOnMissingValue: false);
        else
            key.SetValue(name, value, RegistryValueKind.String);
    }
}
