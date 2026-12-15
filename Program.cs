using VpnShareBridge.Services;
using Microsoft.Win32;

namespace VpnShareBridge;

internal static class Program
{
    private const string MutexName = @"Local\VpnShareBridge_SingleInstance_Mutex";
    private const string ActivateEventName = @"Local\VpnShareBridge_Activate_Event";

    [STAThread]
    private static void Main(string[] args)
    {
        var settings = AppSettings.Load();
        settings.Language = Loc.Normalize(settings.Language);
        Loc.CurrentLanguage = settings.Language;

        if (args.Any(a => string.Equals(a, "--restore", StringComparison.OrdinalIgnoreCase)))
        {
            WindowsProxyManager.Restore(settings.LocalHttpPort);
            new AdbBridgeService().RemoveForwardsAsync(settings).GetAwaiter().GetResult();
            return;
        }

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        using var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);

        if (!createdNew)
        {
            activateEvent.Set();
            return;
        }

        // Clean up any stale proxy settings left by an unexpected power loss/crash.
        var recovered = WindowsProxyManager.RecoverIfLeftover(settings.LocalHttpPort);

        ApplicationConfiguration.Initialize();

        using var mainForm = new MainForm(settings, activateEvent, recovered);

        SessionEndingEventHandler onSessionEnding = (_, _) => mainForm.ForceShutdownCleanup();
        SystemEvents.SessionEnding += onSessionEnding;
        try
        {
            Application.Run(mainForm);
        }
        finally
        {
            SystemEvents.SessionEnding -= onSessionEnding;
            mainForm.ForceShutdownCleanup();
        }
    }
}
