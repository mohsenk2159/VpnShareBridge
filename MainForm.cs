using System.Drawing.Drawing2D;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using VpnShareBridge.Services;

namespace VpnShareBridge;

public sealed class MainForm : Form
{
    private enum BridgeState
    {
        Off,
        Monitoring,
        Connected,
        Stopping,
    }

    private static readonly Color BgDark = Color.FromArgb(15, 23, 42);
    private static readonly Color CardBg = Color.FromArgb(30, 41, 59);
    private static readonly Color CardBorder = Color.FromArgb(51, 65, 85);
    private static readonly Color TextPrimary = Color.FromArgb(248, 250, 252);
    private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);
    private static readonly Color AccentGreen = Color.FromArgb(16, 185, 129);
    private static readonly Color AccentRed = Color.FromArgb(225, 29, 72);
    private static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);
    private static readonly Color AccentBlue = Color.FromArgb(59, 130, 246);
    private static readonly Color InputBg = Color.FromArgb(15, 23, 42);

    private readonly AppSettings _settings;
    private readonly AdbBridgeService _adbService = new();
    private readonly CompanionBridgeService _companionService = new();
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly EventWaitHandle _activateEvent;
    private readonly RegisteredWaitHandle _activateWaitHandle;

    private HttpToSocks5ProxyServer? _proxyServer;
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private BridgeState _state = BridgeState.Off;
    private bool _exiting;

    private (string Host, int Port, string? Username, string? Password) _currentUpstream;
    private string? _lastLogSignature;
    private string? _activeVpnPkg;
    private int? _activeSocksPort;
    private bool _activeFallback;
    private bool _activeViaCompanion;
    private bool _updatingLanguage;

    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _trayMenu;
    private readonly ToolStripMenuItem _trayShowItem;
    private readonly ToolStripMenuItem _trayToggleItem;
    private readonly ToolStripMenuItem _trayExitItem;
    private readonly Icon _iconOff;
    private readonly Icon _iconOn;
    private readonly Icon _iconBusy;

    private readonly Label _lblHeader;
    private readonly Label _lblSubHeader;
    private readonly Button _btnLang;

    private readonly Panel _statusBanner;
    private readonly Label _lblStateTitle;
    private readonly Label _lblStateSubtitle;
    private readonly Label _lblPhoneKey;
    private readonly Label _lblPhoneValue;
    private readonly Label _lblPhoneVpnKey;
    private readonly Label _lblPhoneVpnValue;
    private readonly Label _lblWinProxyKey;
    private readonly Label _lblWinProxyValue;
    private readonly Label _lblIpKey;
    private readonly Label _lblIpValue;

    private readonly Button _btnToggle;
    private readonly Label _lblMode;
    private readonly ComboBox _cmbMode;
    private readonly Label _lblIp;
    private readonly TextBox _txtPhoneIp;
    private readonly Label _lblPort;
    private readonly TextBox _txtAdbPort;
    private readonly Label _lblPin;
    private readonly TextBox _txtCompanionPin;
    private readonly CheckBox _chkKeepInTray;
    private readonly CheckBox _chkAutoStart;
    private readonly Button _btnTestIp;
    private readonly Button _btnWirelessPair;
    private readonly Button _btnPrepareWifi;
    private readonly Button _btnInstallApk;
    private readonly Button _btnMinimizeTray;
    private readonly Button _btnShortcut;
    private readonly Button _btnForceRestore;
    private readonly TextBox _txtLog;

    public MainForm(AppSettings settings, EventWaitHandle activateEvent, bool recoveredLeftover)
    {
        _settings = settings;
        _activateEvent = activateEvent;

        _iconOff = CreateStatusIcon(Color.FromArgb(100, 116, 139));
        _iconBusy = CreateStatusIcon(AccentAmber);
        _iconOn = CreateStatusIcon(AccentGreen);

        Text = "VpnShare Bridge";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = BgDark;
        ForeColor = TextPrimary;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(470, 692);
        RightToLeft = Loc.IsEnglish ? RightToLeft.No : RightToLeft.Yes;
        RightToLeftLayout = false;

        try
        {
            var exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (exeIcon is not null)
                Icon = exeIcon;
        }
        catch
        {
            Icon = _iconOff;
        }

        // Header
        _btnLang = new Button
        {
            Text = Loc.IsEnglish ? "فارسی" : "EN",
            Location = new Point(22, 18),
            Size = new Size(64, 26),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(51, 65, 85),
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            RightToLeft = RightToLeft.No,
        };
        _btnLang.FlatAppearance.BorderSize = 1;
        _btnLang.FlatAppearance.BorderColor = CardBorder;
        _btnLang.Click += (_, _) => ToggleLanguage();

        _lblHeader = new Label
        {
            Text = "VpnShare Bridge",
            Font = new Font("Segoe UI Semibold", 15f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Location = new Point(92, 16),
            Size = new Size(356, 30),
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
        };
        _lblSubHeader = new Label
        {
            Text = "",
            Font = new Font("Segoe UI", 9.5f),
            ForeColor = TextMuted,
            Location = new Point(22, 46),
            Size = new Size(426, 22),
            TextAlign = ContentAlignment.MiddleLeft,
        };

        // Status Card
        var statusCard = CreateCard(22, 76, 426, 186);
        _statusBanner = new Panel
        {
            Location = new Point(14, 12),
            Size = new Size(398, 66),
            BackColor = Color.FromArgb(38, 49, 68),
        };
        _lblStateTitle = new Label
        {
            Text = "",
            Font = new Font("Segoe UI Semibold", 11.5f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Location = new Point(12, 6),
            Size = new Size(374, 24),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _lblStateSubtitle = new Label
        {
            Text = "",
            Font = new Font("Segoe UI", 8.5f),
            ForeColor = TextMuted,
            Location = new Point(12, 31),
            Size = new Size(374, 30),
            TextAlign = ContentAlignment.TopLeft,
        };
        _statusBanner.Controls.Add(_lblStateTitle);
        _statusBanner.Controls.Add(_lblStateSubtitle);

        (_lblPhoneKey, _lblPhoneValue) = AddStatusRow(statusCard, "", "", 86);
        (_lblPhoneVpnKey, _lblPhoneVpnValue) = AddStatusRow(statusCard, "", "", 110);
        (_lblWinProxyKey, _lblWinProxyValue) = AddStatusRow(statusCard, "", "", 134);
        (_lblIpKey, _lblIpValue) = AddStatusRow(statusCard, "", "", 158);
        statusCard.Controls.Add(_statusBanner);

        // Primary Toggle Button
        _btnToggle = new Button
        {
            Text = "",
            UseMnemonic = false,
            Location = new Point(22, 274),
            Size = new Size(426, 46),
            FlatStyle = FlatStyle.Flat,
            BackColor = AccentGreen,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 11.5f, FontStyle.Bold),
            Cursor = Cursors.Hand,
        };
        _btnToggle.FlatAppearance.BorderSize = 0;
        _btnToggle.Click += async (_, _) => await ToggleAsync();

        // Settings Card
        var settingsCard = CreateCard(22, 332, 426, 178);
        _lblMode = new Label
        {
            Text = "",
            Location = new Point(318, 16),
            Size = new Size(94, 24),
            ForeColor = TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _cmbMode = new ComboBox
        {
            Location = new Point(16, 15),
            Size = new Size(296, 26),
            DropDownStyle = ComboBoxStyle.DropDownList,
            DrawMode = DrawMode.OwnerDrawFixed,
            BackColor = InputBg,
            ForeColor = TextPrimary,
            FlatStyle = FlatStyle.Flat,
        };
        _cmbMode.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var bg = (e.State & DrawItemState.Selected) == DrawItemState.Selected ? Color.FromArgb(51, 65, 85) : InputBg;
            using var brush = new SolidBrush(bg);
            e.Graphics.FillRectangle(brush, e.Bounds);
            var text = _cmbMode.Items[e.Index]?.ToString() ?? string.Empty;
            var fg = _cmbMode.Enabled ? TextPrimary : TextMuted;
            var flags = Loc.IsEnglish
                ? (TextFormatFlags.Left | TextFormatFlags.VerticalCenter)
                : (TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.RightToLeft);
            TextRenderer.DrawText(e.Graphics, text, e.Font ?? Font, e.Bounds, fg, flags);
        };
        _cmbMode.Items.AddRange(GetModeItems());
        _cmbMode.SelectedIndex = Math.Clamp((int)_settings.Mode, 0, _cmbMode.Items.Count - 1);
        _cmbMode.SelectedIndexChanged += (_, _) =>
        {
            if (_updatingLanguage || _cmbMode.SelectedIndex < 0) return;
            _settings.Mode = (ConnectionMode)_cmbMode.SelectedIndex;
            _settings.Save();
        };

        _lblIp = new Label
        {
            Text = "",
            Location = new Point(350, 54),
            Size = new Size(64, 24),
            ForeColor = TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _txtPhoneIp = new TextBox
        {
            Text = _settings.PhoneIp,
            Location = new Point(236, 53),
            Size = new Size(112, 25),
            BackColor = InputBg,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            RightToLeft = RightToLeft.No,
            TextAlign = HorizontalAlignment.Center,
        };
        _lblPort = new Label
        {
            Text = "",
            Location = new Point(194, 54),
            Size = new Size(40, 24),
            ForeColor = TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _txtAdbPort = new TextBox
        {
            Text = _settings.AdbPort.ToString(),
            Location = new Point(140, 53),
            Size = new Size(52, 25),
            BackColor = InputBg,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            RightToLeft = RightToLeft.No,
            TextAlign = HorizontalAlignment.Center,
        };
        _lblPin = new Label
        {
            Text = "",
            Location = new Point(92, 54),
            Size = new Size(46, 24),
            ForeColor = TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _txtCompanionPin = new TextBox
        {
            Text = _settings.CompanionPin,
            Location = new Point(16, 53),
            Size = new Size(74, 25),
            BackColor = InputBg,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            RightToLeft = RightToLeft.No,
            TextAlign = HorizontalAlignment.Center,
            MaxLength = 10,
            PlaceholderText = "PIN",
        };
        _txtCompanionPin.TextChanged += (_, _) =>
        {
            _settings.CompanionPin = _txtCompanionPin.Text.Trim();
            _settings.Save();
        };

        _chkKeepInTray = new CheckBox
        {
            Text = "",
            Checked = _settings.KeepInTrayOnClose,
            Location = new Point(16, 86),
            Size = new Size(396, 22),
            ForeColor = TextMuted,
        };
        _chkKeepInTray.CheckedChanged += (_, _) =>
        {
            _settings.KeepInTrayOnClose = _chkKeepInTray.Checked;
            _settings.Save();
        };

        _chkAutoStart = new CheckBox
        {
            Text = "",
            Checked = _settings.AutoStartMonitor,
            Location = new Point(16, 112),
            Size = new Size(396, 22),
            ForeColor = TextMuted,
        };
        _chkAutoStart.CheckedChanged += (_, _) =>
        {
            _settings.AutoStartMonitor = _chkAutoStart.Checked;
            _settings.Save();
        };

        _btnWirelessPair = CreateSecondaryButton("", 208, 140, 204, AccentBlue);
        _btnWirelessPair.Click += (_, _) => BeginInvoke(() => _ = OpenWirelessPairDialogAsync());

        _btnTestIp = CreateSecondaryButton("", 116, 140, 84, Color.FromArgb(51, 65, 85));
        _btnTestIp.Click += async (_, _) => await TestPublicIpAsync();

        _btnMinimizeTray = CreateSecondaryButton("", 16, 140, 92, Color.FromArgb(51, 65, 85));
        _btnMinimizeTray.Click += (_, _) => HideToTray();

        settingsCard.Controls.AddRange(new Control[]
        {
            _lblMode, _cmbMode, _lblIp, _txtPhoneIp, _lblPort, _txtAdbPort, _lblPin, _txtCompanionPin,
            _chkKeepInTray, _chkAutoStart, _btnWirelessPair, _btnTestIp, _btnMinimizeTray
        });

        // Utility row (4 compact buttons across 426px)
        _btnForceRestore = CreateSecondaryButton("", 346, 518, 102, Color.FromArgb(71, 85, 105));
        _btnForceRestore.Click += async (_, _) => await ForceRestoreFromUiAsync();

        _btnPrepareWifi = CreateSecondaryButton("", 238, 518, 100, Color.FromArgb(71, 85, 105));
        _btnPrepareWifi.Click += async (_, _) => await PrepareWifiFromUiAsync();

        _btnInstallApk = CreateSecondaryButton("", 130, 518, 100, Color.FromArgb(71, 85, 105));
        _btnInstallApk.Click += async (_, _) => await InstallCompanionApkFromUiAsync();

        _btnShortcut = CreateSecondaryButton("", 22, 518, 100, Color.FromArgb(71, 85, 105));
        _btnShortcut.Click += (_, _) => CreateDesktopShortcut();

        // Log area
        _txtLog = new TextBox
        {
            Location = new Point(22, 558),
            Size = new Size(426, 114),
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = CardBg,
            ForeColor = TextMuted,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 8.5f),
        };

        Controls.AddRange(new Control[]
        {
            _btnLang, _lblHeader, _lblSubHeader, statusCard, _btnToggle, settingsCard,
            _btnForceRestore, _btnPrepareWifi, _btnInstallApk, _btnShortcut, _txtLog
        });

        // Tray Icon
        _trayMenu = new ContextMenuStrip();
        _trayShowItem = new ToolStripMenuItem("");
        _trayShowItem.Click += (_, _) => RestoreFromTray();
        _trayToggleItem = new ToolStripMenuItem("");
        _trayToggleItem.Click += async (_, _) => await ToggleAsync();
        _trayExitItem = new ToolStripMenuItem("");
        _trayExitItem.Click += (_, _) => ExitApplication();
        _trayMenu.Items.AddRange(new ToolStripItem[] { _trayShowItem, _trayToggleItem, new ToolStripSeparator(), _trayExitItem });

        _trayIcon = new NotifyIcon
        {
            Icon = _iconOff,
            Text = "",
            ContextMenuStrip = _trayMenu,
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        _activateWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => BeginInvoke(RestoreFromTray),
            state: null,
            millisecondsTimeOutInterval: -1,
            executeOnlyOnce: false);

        ApplyLanguageToUi(resetIdleTexts: true);
        AppendLog(Loc.Tr(
            "موتور هوشمند آماده است. هر VPN فعالی روی گوشی را به‌صورت خودکار پیدا و متصل می‌کند.",
            "Smart monitor is ready. Any active VPN on your phone will be auto-detected and connected."));
        if (recoveredLeftover)
            AppendLog(Loc.Tr(
                "تنظیمات پراکسی باقی‌مانده از اجرای قبلی با موفقیت به حالت عادی بازگردانده شد.",
                "Leftover proxy settings from a previous session were safely restored to normal."));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_settings.AutoStartMonitor && _state == BridgeState.Off)
            _ = StartEngineAsync();
    }

    public void ForceShutdownCleanup()
    {
        try
        {
            _monitorCts?.Cancel();
        }
        catch
        {
            // Ignore.
        }

        if (_proxyServer is not null)
        {
            var serverToDispose = _proxyServer;
            _proxyServer = null;
            try
            {
                Task.Run(async () => await serverToDispose.DisposeAsync().ConfigureAwait(false))
                    .Wait(TimeSpan.FromSeconds(1.5));
            }
            catch
            {
                // Ignore.
            }
        }

        try
        {
            WindowsProxyManager.Restore(_settings.LocalHttpPort);
        }
        catch
        {
            // Ignore.
        }

        try
        {
            Task.Run(async () => await _adbService.RemoveForwardsAsync(_settings).ConfigureAwait(false))
                .Wait(TimeSpan.FromSeconds(1.5));
        }
        catch
        {
            // Ignore.
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing && _settings.KeepInTrayOnClose && _state != BridgeState.Off)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _exiting = true;
        ForceShutdownCleanup();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _activateWaitHandle.Unregister(null);
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _iconOff.Dispose();
            _iconOn.Dispose();
            _iconBusy.Dispose();
            _stateLock.Dispose();
        }
        base.Dispose(disposing);
    }

    private async Task ToggleAsync()
    {
        if (_state == BridgeState.Off)
            await StartEngineAsync();
        else if (_state is BridgeState.Monitoring or BridgeState.Connected)
            await StopEngineAsync();
    }

    private async Task StartEngineAsync()
    {
        await _stateLock.WaitAsync();
        try
        {
            if (_state != BridgeState.Off)
                return;

            SaveUiInputsToSettings();
            _lastLogSignature = null;
            _activeVpnPkg = null;
            _activeSocksPort = null;
            _activeFallback = false;
            _activeViaCompanion = false;
            _currentUpstream = ("127.0.0.1", _settings.LocalSocksPort, null, null);

            _state = BridgeState.Monitoring;
            UpdateUiState(
                Loc.Tr("پایش هوشمند فعال — در حال جستجوی گوشی...", "Smart Monitor active — searching for phone..."),
                Loc.Tr("به‌محض روشن شدن هر VPN روی گوشی، خودکار متصل می‌شود.", "Auto-connects as soon as any VPN starts on your phone."));
            LogOnce("start", Loc.Tr($"موتور هوشمند در حالت {_settings.Mode} روشن شد.", $"Smart monitor started in {_settings.Mode} mode."));

            _monitorCts = new CancellationTokenSource();
            _monitorTask = RunSmartMonitorLoopAsync(_monitorCts.Token);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private async Task StopEngineAsync()
    {
        await _stateLock.WaitAsync();
        try
        {
            if (_state == BridgeState.Off)
                return;

            _state = BridgeState.Stopping;
            UpdateUiState(
                Loc.Tr("در حال خاموش کردن موتور هوشمند...", "Stopping Smart Monitor..."),
                Loc.Tr("بازگردانی تنظیمات عادی ویندوز", "Restoring normal Windows network settings"));

            if (_monitorCts is not null)
            {
                await _monitorCts.CancelAsync();
                if (_monitorTask is not null)
                {
                    try
                    {
                        await _monitorTask.WaitAsync(TimeSpan.FromSeconds(3));
                    }
                    catch
                    {
                        // Ignore cancellation/timeout.
                    }
                }
                _monitorCts.Dispose();
                _monitorCts = null;
                _monitorTask = null;
            }

            await TeardownProxyAndAdbAsync();

            _activeVpnPkg = null;
            _activeSocksPort = null;
            _lastLogSignature = null;
            _state = BridgeState.Off;

            _lblPhoneValue.Text = Loc.Tr("قطع شده", "Disconnected");
            _lblPhoneValue.ForeColor = TextMuted;
            _lblPhoneVpnValue.Text = Loc.Tr("غیرفعال در لپ‌تاپ", "Inactive on PC");
            _lblPhoneVpnValue.ForeColor = TextMuted;
            _lblWinProxyValue.Text = Loc.Tr("خاموش (عادی)", "Off (Direct)");
            _lblWinProxyValue.ForeColor = TextMuted;
            _lblIpValue.Text = Loc.Tr("حالت مستقیم", "Direct connection");
            _lblIpValue.ForeColor = TextMuted;

            UpdateUiState(
                Loc.Tr("خاموش — حالت عادی ویندوز", "Off — Direct Windows Connection"),
                Loc.Tr("همه تنظیمات به حالت نرمال برگشت.", "All network settings restored to normal."));
            AppendLog(Loc.Tr(
                "[OK] موتور هوشمند خاموش شد و اینترنت ویندوز به حالت عادی برگشت.",
                "[OK] Smart monitor stopped and Windows proxy restored to normal."));
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private async Task RunSmartMonitorLoopAsync(CancellationToken ct)
    {
        var consecutiveVpnMisses = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_settings.Mode == ConnectionMode.CompanionOnly)
                {
                    await RunCompanionMonitorStepAsync(ct);
                    await Task.Delay(2500, ct);
                    continue;
                }

                if (_settings.Mode == ConnectionMode.Auto && _activeViaCompanion)
                {
                    if (await RunCompanionMonitorStepAsync(ct))
                    {
                        await Task.Delay(2500, ct);
                        continue;
                    }
                    _activeViaCompanion = false;
                }

                PhoneBridgeStatus? status = null;
                Exception? adbError = null;
                try
                {
                    status = await _adbService.EnsureConnectedAndForwardedAsync(_settings, ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    adbError = ex;
                }

                if (ct.IsCancellationRequested) break;

                if (status is null && _settings.Mode == ConnectionMode.Auto)
                {
                    var handledByCompanion = await RunCompanionMonitorStepAsync(ct, fallbackFromAdbError: adbError);
                    if (handledByCompanion)
                    {
                        await Task.Delay(2500, ct);
                        continue;
                    }
                }

                if (status is null)
                    throw adbError ?? new InvalidOperationException(Loc.Tr("گوشی متصل نیست.", "Phone is not connected."));

                if (status.IsPhoneVpnActive && status.IsSocksPortOpen)
                {
                    consecutiveVpnMisses = 0;
                    _currentUpstream = ("127.0.0.1", _settings.LocalSocksPort, null, null);

                    if (_proxyServer is null)
                    {
                        _proxyServer = new HttpToSocks5ProxyServer(_settings.LocalHttpPort, () => _currentUpstream);
                        _proxyServer.Start();
                    }

                    if (!WindowsProxyManager.IsEnabledFor(_settings.LocalHttpPort))
                    {
                        WindowsProxyManager.Enable(_settings.LocalHttpPort);
                    }

                    var vpnChanged = _state != BridgeState.Connected ||
                                     _activeViaCompanion ||
                                     _activeVpnPkg != status.ActiveVpnPackage ||
                                     _activeSocksPort != status.ActiveSocksPort ||
                                     _activeFallback != status.UsedFallbackRelay;

                    _state = BridgeState.Connected;
                    _activeViaCompanion = false;
                    _activeVpnPkg = status.ActiveVpnPackage;
                    _activeSocksPort = status.ActiveSocksPort;
                    _activeFallback = status.UsedFallbackRelay;

                    var vpnName = AdbBridgeService.FormatPackageDisplayName(status.ActiveVpnPackage);
                    var modeInfo = status.UsedFallbackRelay
                        ? Loc.Tr($"رله داخلی، پورت {status.ActiveSocksPort}", $"Embedded relay, port {status.ActiveSocksPort}")
                        : Loc.Tr($"پورت {status.ActiveSocksPort}", $"Port {status.ActiveSocksPort}");

                    BeginInvoke(() =>
                    {
                        if (_state != BridgeState.Connected) return;
                        ApplyPhoneStatus(status);
                        _lblWinProxyValue.Text = Loc.Tr($"فعال (127.0.0.1:{_settings.LocalHttpPort})", $"Active (127.0.0.1:{_settings.LocalHttpPort})");
                        _lblWinProxyValue.ForeColor = AccentGreen;
                        UpdateUiState(
                            Loc.Tr($"روشن — متصل به {vpnName}", $"Active — Connected to {vpnName}"),
                            Loc.Tr($"پایش خودکار فعال • {status.TransportLabel}", $"Smart Monitor Active • {status.TransportLabel}"));
                        if (vpnChanged)
                        {
                            LogOnce($"connected:{status.ActiveVpnPackage}:{status.ActiveSocksPort}:{status.UsedFallbackRelay}",
                                Loc.Tr(
                                    $"[OK] متصل شد به {vpnName} ({modeInfo}) از طریق {status.TransportLabel}.",
                                    $"[OK] Connected to {vpnName} ({modeInfo}) via {status.TransportLabel}."));
                            if (!Visible)
                                _trayIcon.ShowBalloonTip(2000, "VpnShare Bridge", Loc.Tr($"متصل به {vpnName}", $"Connected to {vpnName}"), ToolTipIcon.Info);
                            _ = TestPublicIpAsync(silentWhenFail: true);
                        }
                    });
                }
                else
                {
                    consecutiveVpnMisses++;
                    if (_state == BridgeState.Connected && consecutiveVpnMisses == 1)
                    {
                        await Task.Delay(1200, ct);
                        continue;
                    }

                    var wasConnected = _state == BridgeState.Connected;
                    await PauseProxyToStandbyAsync(removeForwards: false);
                    _state = BridgeState.Monitoring;
                    _activeViaCompanion = false;
                    _activeVpnPkg = null;
                    _activeSocksPort = null;

                    var msg = status.WarningMessage ?? Loc.Tr("در انتظار روشن شدن VPN روی گوشی...", "Waiting for a VPN to start on phone...");
                    BeginInvoke(() =>
                    {
                        if (_state is BridgeState.Off or BridgeState.Stopping) return;
                        ApplyPhoneStatus(status);
                        _lblWinProxyValue.Text = Loc.Tr("خاموش (حالت انتظار عادی)", "Off (Standby / Direct)");
                        _lblWinProxyValue.ForeColor = TextMuted;
                        if (wasConnected)
                        {
                            _lblIpValue.Text = Loc.Tr("حالت مستقیم", "Direct connection");
                            _lblIpValue.ForeColor = TextMuted;
                            if (!Visible)
                                _trayIcon.ShowBalloonTip(2000, "VpnShare Bridge", Loc.Tr("VPN گوشی قطع شد؛ اینترنت به حالت عادی برگشت.", "Phone VPN stopped; Windows restored to direct internet."), ToolTipIcon.Warning);
                        }
                        UpdateUiState(
                            Loc.Tr("پایش هوشمند — در انتظار VPN گوشی", "Smart Monitor — Waiting for Phone VPN"),
                            $"{status.TransportLabel} • {msg}");
                        LogOnce($"standby:{status.ActiveVpnPackage}:{msg}",
                            Loc.Tr($"[WAIT] {msg} اینترنت لپ‌تاپ در حالت عادی است.", $"[WAIT] {msg} Windows internet is direct."));
                    });
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                consecutiveVpnMisses = 0;
                var wasConnected = _state == BridgeState.Connected;
                await PauseProxyToStandbyAsync(removeForwards: true);
                _state = BridgeState.Monitoring;
                _activeVpnPkg = null;
                _activeSocksPort = null;

                BeginInvoke(() =>
                {
                    if (_state is BridgeState.Off or BridgeState.Stopping) return;
                    _lblPhoneValue.Text = Loc.Tr("در انتظار گوشی...", "Waiting for phone...");
                    _lblPhoneValue.ForeColor = AccentAmber;
                    _lblPhoneVpnValue.Text = Loc.Tr("نامشخص", "Unknown");
                    _lblPhoneVpnValue.ForeColor = TextMuted;
                    _lblWinProxyValue.Text = Loc.Tr("خاموش (حالت انتظار عادی)", "Off (Standby / Direct)");
                    _lblWinProxyValue.ForeColor = TextMuted;
                    if (wasConnected)
                    {
                        _lblIpValue.Text = Loc.Tr("حالت مستقیم", "Direct connection");
                        _lblIpValue.ForeColor = TextMuted;
                    }
                    UpdateUiState(
                        Loc.Tr("پایش هوشمند — در انتظار اتصال گوشی", "Smart Monitor — Waiting for Phone"),
                        ex.Message);
                    LogOnce($"waitphone:{ex.Message}", $"[WAIT] {ex.Message}");
                });
            }

            try
            {
                await Task.Delay(2500, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<bool> RunCompanionMonitorStepAsync(CancellationToken ct, Exception? fallbackFromAdbError = null)
    {
        var companion = await _companionService.DiscoverAsync(_settings, ct);
        if (companion is null)
        {
            if (_settings.Mode == ConnectionMode.CompanionOnly)
                throw new InvalidOperationException(Loc.Tr(
                    "اپ موبایل در وای‌فای پاسخ نداد. اگر VPN گوشی روشن است گزینه «Bypass LAN» را در VPN روشن کنید یا حالت برنامه را روی «خودکار» بگذارید.",
                    "Mobile Companion did not respond on Wi-Fi. Enable \"Bypass LAN\" in your phone VPN app or switch connection mode to Auto."));
            return false;
        }

        if (!string.IsNullOrWhiteSpace(companion.Ip) && _settings.PhoneIp != companion.Ip)
        {
            _settings.PhoneIp = companion.Ip;
            _settings.Save();
        }

        var pin = _settings.CompanionPin.Trim();
        if (!companion.VpnActive)
        {
            var wasConnected = _state == BridgeState.Connected;
            await PauseProxyToStandbyAsync(removeForwards: false);
            _state = BridgeState.Monitoring;
            _activeViaCompanion = false;
            _activeVpnPkg = null;
            _activeSocksPort = null;

            BeginInvoke(() =>
            {
                if (_state is BridgeState.Off or BridgeState.Stopping) return;
                _lblPhoneValue.Text = Loc.Tr($"اپ موبایل ({companion.Name} • {companion.Ip})", $"Mobile App ({companion.Name} • {companion.Ip})");
                _lblPhoneValue.ForeColor = AccentGreen;
                _lblPhoneVpnValue.Text = Loc.Tr("خاموش — VPN را در گوشی روشن کنید", "Off — turn ON VPN on your phone");
                _lblPhoneVpnValue.ForeColor = AccentAmber;
                _lblWinProxyValue.Text = Loc.Tr("خاموش (حالت انتظار عادی)", "Off (Standby / Direct)");
                _lblWinProxyValue.ForeColor = TextMuted;
                _txtPhoneIp.Text = companion.Ip;
                if (wasConnected)
                {
                    _lblIpValue.Text = Loc.Tr("حالت مستقیم", "Direct connection");
                    _lblIpValue.ForeColor = TextMuted;
                }
                UpdateUiState(
                    Loc.Tr("اپ موبایل متصل — در انتظار VPN گوشی", "Mobile App Connected — Waiting for VPN"),
                    $"{companion.Name} ({companion.Ip}:{companion.SocksPort})");
                LogOnce($"comp-wait-vpn:{companion.Ip}", Loc.Tr(
                    "[WAIT] اپ همراه گوشی متصل شد؛ در انتظار روشن شدن VPN روی گوشی.",
                    "[WAIT] Mobile Companion connected; waiting for phone VPN."));
            });
            return true;
        }

        var (authOk, needsPin) = await _companionService.VerifySocksAuthAsync(companion.Ip, companion.SocksPort, pin, ct);
        if (!authOk)
        {
            await PauseProxyToStandbyAsync(removeForwards: false);
            _state = BridgeState.Monitoring;
            _activeViaCompanion = false;

            var reason = needsPin
                ? Loc.Tr("کد اتصال (PIN) اپ موبایل را در کادر «PIN اپ» وارد کنید.", "Enter the Mobile App PIN inside the \"PIN\" field.")
                : Loc.Tr("پورت اپ همراه موبایل پاسخ نداد.", "Mobile Companion port did not respond.");

            BeginInvoke(() =>
            {
                if (_state is BridgeState.Off or BridgeState.Stopping) return;
                _lblPhoneValue.Text = Loc.Tr($"اپ موبایل ({companion.Name} • {companion.Ip})", $"Mobile App ({companion.Name} • {companion.Ip})");
                _lblPhoneValue.ForeColor = AccentAmber;
                _lblPhoneVpnValue.Text = needsPin
                    ? Loc.Tr("نیاز به کد PIN صحیح", "Valid PIN required")
                    : Loc.Tr("خطای اتصال به پورت اپ", "Port connection error");
                _lblPhoneVpnValue.ForeColor = AccentRed;
                _lblWinProxyValue.Text = Loc.Tr("خاموش (حالت انتظار عادی)", "Off (Standby / Direct)");
                _lblWinProxyValue.ForeColor = TextMuted;
                _txtPhoneIp.Text = companion.Ip;
                UpdateUiState(Loc.Tr("نیاز به کد اتصال اپ موبایل", "Mobile App PIN Required"), reason);
                LogOnce($"comp-auth:{needsPin}:{companion.Ip}", $"[WARN] {reason}");
            });
            return true;
        }

        _currentUpstream = (
            companion.Ip,
            companion.SocksPort,
            companion.AuthRequired ? "vpnshare" : null,
            companion.AuthRequired ? pin : null);

        if (_proxyServer is null)
        {
            _proxyServer = new HttpToSocks5ProxyServer(_settings.LocalHttpPort, () => _currentUpstream);
            _proxyServer.Start();
        }

        if (!WindowsProxyManager.IsEnabledFor(_settings.LocalHttpPort))
            WindowsProxyManager.Enable(_settings.LocalHttpPort);

        var switched = _state != BridgeState.Connected ||
                       !_activeViaCompanion ||
                       _activeSocksPort != companion.SocksPort;

        _state = BridgeState.Connected;
        _activeViaCompanion = true;
        _activeVpnPkg = "companion";
        _activeSocksPort = companion.SocksPort;
        _activeFallback = false;

        BeginInvoke(() =>
        {
            if (_state != BridgeState.Connected) return;
            _lblPhoneValue.Text = Loc.Tr($"اپ موبایل ({companion.Name} • {companion.Ip})", $"Mobile App ({companion.Name} • {companion.Ip})");
            _lblPhoneValue.ForeColor = AccentGreen;
            _lblPhoneVpnValue.Text = Loc.Tr($"VPN فعال (اپ موبایل، پورت {companion.SocksPort})", $"VPN Active (Mobile App, port {companion.SocksPort})");
            _lblPhoneVpnValue.ForeColor = AccentGreen;
            _lblWinProxyValue.Text = Loc.Tr($"فعال (127.0.0.1:{_settings.LocalHttpPort})", $"Active (127.0.0.1:{_settings.LocalHttpPort})");
            _lblWinProxyValue.ForeColor = AccentGreen;
            _txtPhoneIp.Text = companion.Ip;
            UpdateUiState(
                Loc.Tr($"روشن — متصل از طریق اپ موبایل ({companion.Name})", $"Active — Connected via Mobile App ({companion.Name})"),
                Loc.Tr($"بدون نیاز به ADB • {companion.Ip}:{companion.SocksPort}", $"No ADB needed • {companion.Ip}:{companion.SocksPort}"));
            if (switched)
            {
                LogOnce($"comp-ok:{companion.Ip}:{companion.SocksPort}",
                    Loc.Tr(
                        $"[OK] متصل شد به اپ همراه موبایل ({companion.Name} - {companion.Ip}:{companion.SocksPort}).",
                        $"[OK] Connected to Mobile Companion ({companion.Name} - {companion.Ip}:{companion.SocksPort})."));
                if (!Visible)
                    _trayIcon.ShowBalloonTip(2000, "VpnShare Bridge", Loc.Tr($"متصل از طریق اپ موبایل ({companion.Name})", $"Connected via Mobile App ({companion.Name})"), ToolTipIcon.Info);
                _ = TestPublicIpAsync(silentWhenFail: true);
            }
        });
        return true;
    }

    private async Task InstallCompanionApkFromUiAsync()
    {
        var baseDir = Path.GetDirectoryName(Environment.ProcessPath ?? Application.ExecutablePath) ?? AppContext.BaseDirectory;
        var apkPath = Path.Combine(baseDir, "VpnShareBridgeMobile.apk");
        if (!File.Exists(apkPath))
        {
            MessageBox.Show(
                this,
                Loc.Tr($"فایل نصبی اپ موبایل کنار برنامه پیدا نشد:\n{apkPath}", $"Mobile companion APK not found beside executable:\n{apkPath}"),
                Loc.Tr("فایل پیدا نشد", "File Not Found"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _btnInstallApk.Enabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var target = await _adbService.InstallCompanionApkAsync(_settings, apkPath, cts.Token);
            AppendLog(Loc.Tr($"[OK] اپلیکیشن همراه موبایل با موفقیت روی {target} نصب شد.", $"[OK] Mobile Companion installed on {target}."));
            MessageBox.Show(
                this,
                Loc.Tr(
                    $"اپلیکیشن «VpnShare Bridge» با موفقیت روی گوشی ({target}) نصب شد.\nحالا می‌توانید از آن بدون نیاز به کابل و بدون Developer Options استفاده کنید.",
                    $"\"VpnShare Bridge\" was installed on your phone ({target}).\nYou can now use it without USB or Developer Options (make sure Bypass LAN is ON in your VPN app)."),
                Loc.Tr("نصب موفق", "Install Succeeded"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] {ex.Message}");
            MessageBox.Show(this, ex.Message, Loc.Tr("خطا در نصب اپ موبایل", "Mobile APK Install Error"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _btnInstallApk.Enabled = true;
        }
    }

    private async Task PauseProxyToStandbyAsync(bool removeForwards)
    {
        if (_proxyServer is not null)
        {
            await _proxyServer.DisposeAsync();
            _proxyServer = null;
        }

        WindowsProxyManager.Restore(_settings.LocalHttpPort);
        if (removeForwards)
            await _adbService.RemoveForwardsAsync(_settings);
    }

    private async Task TeardownProxyAndAdbAsync()
    {
        await PauseProxyToStandbyAsync(removeForwards: true);
    }

    private void ApplyPhoneStatus(PhoneBridgeStatus status)
    {
        _lblPhoneValue.Text = status.TransportLabel;
        _lblPhoneValue.ForeColor = AccentGreen;
        _txtPhoneIp.Text = _settings.PhoneIp;

        var vpnName = AdbBridgeService.FormatPackageDisplayName(status.ActiveVpnPackage);
        if (status.IsPhoneVpnActive && status.IsSocksPortOpen)
        {
            _lblPhoneVpnValue.Text = status.UsedFallbackRelay
                ? Loc.Tr($"{vpnName} فعال (رله داخلی، پورت {status.ActiveSocksPort})", $"{vpnName} Active (Relay, port {status.ActiveSocksPort})")
                : Loc.Tr($"{vpnName} فعال (پورت {status.ActiveSocksPort})", $"{vpnName} Active (port {status.ActiveSocksPort})");
            _lblPhoneVpnValue.ForeColor = AccentGreen;
        }
        else if (status.IsPhoneVpnActive)
        {
            _lblPhoneVpnValue.Text = Loc.Tr($"{vpnName} فعال (در حال آماده‌سازی)", $"{vpnName} Active (Preparing)");
            _lblPhoneVpnValue.ForeColor = AccentAmber;
        }
        else
        {
            _lblPhoneVpnValue.Text = Loc.Tr("خاموش — در انتظار روشن شدن VPN", "Off — Waiting for VPN");
            _lblPhoneVpnValue.ForeColor = AccentAmber;
        }
    }

    private async Task TestPublicIpAsync(bool silentWhenFail = false)
    {
        _btnTestIp.Enabled = false;
        _lblIpValue.Text = Loc.Tr("در حال بررسی...", "Checking...");
        _lblIpValue.ForeColor = AccentAmber;

        try
        {
            using var handler = new HttpClientHandler { UseProxy = true };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            var ip = (await http.GetStringAsync("https://checkip.amazonaws.com")).Trim();

            var geoText = string.Empty;
            try
            {
                using var directHandler = new HttpClientHandler { UseProxy = false };
                using var directHttp = new HttpClient(directHandler) { Timeout = TimeSpan.FromSeconds(4) };
                var json = await directHttp.GetStringAsync($"https://ipinfo.io/{ip}/json");
                using var doc = JsonDocument.Parse(json);
                var country = doc.RootElement.TryGetProperty("country", out var c) ? c.GetString() : null;
                var city = doc.RootElement.TryGetProperty("city", out var ci) ? ci.GetString() : null;
                if (!string.IsNullOrEmpty(country))
                    geoText = string.IsNullOrEmpty(city) ? $" ({country})" : $" ({city} / {country})";
            }
            catch
            {
                // Geo lookup is optional.
            }

            _lblIpValue.Text = $"{ip}{geoText}";
            _lblIpValue.ForeColor = _state == BridgeState.Connected ? AccentGreen : TextPrimary;
            AppendLog(Loc.Tr($"IP خروجی فعلی: {ip}{geoText}", $"Current exit IP: {ip}{geoText}"));
        }
        catch (Exception ex)
        {
            _lblIpValue.Text = Loc.Tr("خطا در بررسی IP", "IP check failed");
            _lblIpValue.ForeColor = AccentRed;
            if (!silentWhenFail)
                AppendLog(Loc.Tr($"[WARN] تست IP ناموفق بود: {ex.Message}", $"[WARN] IP check failed: {ex.Message}"));
        }
        finally
        {
            _btnTestIp.Enabled = true;
        }
    }

    private async Task OpenWirelessPairDialogAsync()
    {
        using var pairForm = new WirelessPairForm(_settings, _adbService);
        if (pairForm.ShowDialog(this) != DialogResult.OK)
            return;

        _txtPhoneIp.Text = _settings.PhoneIp;
        _txtAdbPort.Text = _settings.AdbPort.ToString();
        if (_settings.Mode == ConnectionMode.UsbOnly)
        {
            _settings.Mode = ConnectionMode.Auto;
            _cmbMode.SelectedIndex = (int)ConnectionMode.Auto;
            _settings.Save();
        }

        AppendLog(Loc.Tr(
            $"[OK] جفت‌سازی بی‌سیم با {pairForm.ConnectedTarget ?? $"{_settings.PhoneIp}:{_settings.AdbPort}"} انجام شد.",
            $"[OK] Wireless pairing succeeded with {pairForm.ConnectedTarget ?? $"{_settings.PhoneIp}:{_settings.AdbPort}"}."));
        if (_state == BridgeState.Off)
            await StartEngineAsync();
    }

    private async Task PrepareWifiFromUiAsync()
    {
        SaveUiInputsToSettings();
        _btnPrepareWifi.Enabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var ip = await _adbService.PrepareWifiNowAsync(_settings, cts.Token);
            _txtPhoneIp.Text = _settings.PhoneIp;
            AppendLog(Loc.Tr(
                $"[OK] حالت بی‌سیم روی {ip}:{_settings.AdbPort} فعال شد. می‌توانید کابل USB را جدا کنید.",
                $"[OK] Wireless ADB enabled on {ip}:{_settings.AdbPort}. You may unplug the USB cable."));
            MessageBox.Show(
                this,
                Loc.Tr(
                    $"اتصال بی‌سیم روی {ip}:{_settings.AdbPort} فعال و آماده شد.\nاکنون می‌توانید کابل USB را جدا کنید.",
                    $"Wireless connection enabled on {ip}:{_settings.AdbPort}.\nYou can now unplug your USB cable."),
                Loc.Tr("آماده‌سازی Wi-Fi", "Wi-Fi Setup"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] {ex.Message}");
            MessageBox.Show(this, ex.Message, Loc.Tr("آماده‌سازی Wi-Fi", "Wi-Fi Setup"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _btnPrepareWifi.Enabled = true;
        }
    }

    private async Task ForceRestoreFromUiAsync()
    {
        await StopEngineAsync();
        WindowsProxyManager.Restore(_settings.LocalHttpPort);
        await _adbService.RemoveForwardsAsync(_settings);
        _lblWinProxyValue.Text = Loc.Tr("خاموش (عادی)", "Off (Direct)");
        _lblWinProxyValue.ForeColor = TextMuted;
        UpdateUiState(
            Loc.Tr("خاموش — حالت عادی ویندوز", "Off — Direct Windows Connection"),
            Loc.Tr("تنظیمات پراکسی ویندوز به اجبار پاک‌سازی شد.", "Windows proxy settings forcefully restored to normal."));
        AppendLog(Loc.Tr(
            "[OK] بازگردانی اجباری انجام شد. تنظیمات پراکسی ویندوز عادی است.",
            "[OK] Force restore complete. Windows proxy settings are back to normal."));
    }

    private void CreateDesktopShortcut()
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var shortcutPath = Path.Combine(desktop, "VpnShare Bridge.lnk");
            var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
            var workDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;

            var shellType = Type.GetTypeFromProgID("WScript.Shell")
                ?? throw new InvalidOperationException(Loc.Tr("WScript.Shell در دسترس نیست.", "WScript.Shell is unavailable."));
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = exePath;
            shortcut.WorkingDirectory = workDir;
            shortcut.Description = "VpnShare Bridge - Smart Mobile VPN Bridge";
            shortcut.IconLocation = $"{exePath},0";
            shortcut.Save();
            Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);

            AppendLog(Loc.Tr($"[OK] میانبر روی دسکتاپ ساخته شد: {shortcutPath}", $"[OK] Desktop shortcut created: {shortcutPath}"));
            MessageBox.Show(
                this,
                Loc.Tr("میانبر «VpnShare Bridge» روی دسکتاپ ساخته شد.", "Desktop shortcut \"VpnShare Bridge\" created."),
                Loc.Tr("ساخت میانبر", "Shortcut Created"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                Loc.Tr($"خطا در ساخت میانبر: {ex.Message}", $"Shortcut error: {ex.Message}"),
                Loc.Tr("خطا", "Error"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void SaveUiInputsToSettings()
    {
        var ip = _txtPhoneIp.Text.Trim();
        if (!string.IsNullOrWhiteSpace(ip))
            _settings.PhoneIp = ip;
        if (int.TryParse(_txtAdbPort.Text.Trim(), out var port) && port is > 0 and <= 65535)
            _settings.AdbPort = port;
        _settings.CompanionPin = _txtCompanionPin.Text.Trim();
        _settings.Mode = (ConnectionMode)_cmbMode.SelectedIndex;
        _settings.KeepInTrayOnClose = _chkKeepInTray.Checked;
        _settings.AutoStartMonitor = _chkAutoStart.Checked;
        _settings.Language = Loc.CurrentLanguage;
        _settings.Save();
    }

    private static object[] GetModeItems() =>
    [
        Loc.Tr("خودکار (USB / Wi-Fi ADB / اپ موبایل)", "Auto (USB / Wi-Fi ADB / Mobile App)"),
        Loc.Tr("فقط بی‌سیم (Wi-Fi ADB)", "Wi-Fi ADB Only"),
        Loc.Tr("فقط کابل USB", "USB Cable Only"),
        Loc.Tr("فقط اپ همراه موبایل (بدون ADB)", "Mobile App Only (No ADB)"),
    ];

    private void ToggleLanguage()
    {
        _settings.Language = Loc.IsEnglish ? "fa" : "en";
        Loc.CurrentLanguage = _settings.Language;
        _settings.Save();
        ApplyLanguageToUi(resetIdleTexts: _state == BridgeState.Off);
    }

    private void ApplyLanguageToUi(bool resetIdleTexts)
    {
        var en = Loc.IsEnglish;
        RightToLeft = en ? RightToLeft.No : RightToLeft.Yes;
        _txtLog.RightToLeft = en ? RightToLeft.No : RightToLeft.Yes;
        _trayMenu.RightToLeft = en ? RightToLeft.No : RightToLeft.Yes;
        _chkKeepInTray.RightToLeft = en ? RightToLeft.No : RightToLeft.Yes;
        _chkAutoStart.RightToLeft = en ? RightToLeft.No : RightToLeft.Yes;

        _btnLang.Text = en ? "فارسی" : "EN";
        _btnLang.Location = new Point(en ? 384 : 22, 18);
        _lblHeader.Location = new Point(en ? 22 : 92, 16);
        _lblHeader.Size = new Size(356, 30);
        _lblHeader.TextAlign = en ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
        _lblSubHeader.Text = Loc.Tr(
            "موتور هوشمند اتصال لپ‌تاپ به هر VPN فعال گوشی",
            "Share any active mobile VPN with your Windows laptop");

        // Status rows layout
        void PositionStatusRow(Label key, Label val, string keyText)
        {
            key.Text = keyText;
            if (en)
            {
                key.Location = new Point(14, key.Location.Y);
                key.Size = new Size(124, 20);
                key.TextAlign = ContentAlignment.MiddleLeft;
                val.Location = new Point(140, val.Location.Y);
                val.Size = new Size(272, 20);
                val.TextAlign = ContentAlignment.MiddleRight;
            }
            else
            {
                key.Location = new Point(300, key.Location.Y);
                key.Size = new Size(112, 20);
                key.TextAlign = ContentAlignment.MiddleLeft;
                val.Location = new Point(14, val.Location.Y);
                val.Size = new Size(282, 20);
                val.TextAlign = ContentAlignment.MiddleLeft;
            }
        }

        PositionStatusRow(_lblPhoneKey, _lblPhoneValue, Loc.Tr("اتصال گوشی:", "Phone Link:"));
        PositionStatusRow(_lblPhoneVpnKey, _lblPhoneVpnValue, Loc.Tr("VPN گوشی:", "Phone VPN:"));
        PositionStatusRow(_lblWinProxyKey, _lblWinProxyValue, Loc.Tr("پراکسی ویندوز:", "Win Proxy:"));
        PositionStatusRow(_lblIpKey, _lblIpValue, Loc.Tr("آی‌پی فعلی:", "Exit IP:"));

        // Settings card layout
        if (en)
        {
            _lblMode.Location = new Point(16, 16);
            _lblMode.Size = new Size(94, 24);
            _cmbMode.Location = new Point(114, 15);
            _cmbMode.Size = new Size(296, 26);

            _lblIp.Location = new Point(16, 54);
            _lblIp.Size = new Size(64, 24);
            _txtPhoneIp.Location = new Point(82, 53);
            _txtPhoneIp.Size = new Size(110, 25);

            _lblPort.Location = new Point(198, 54);
            _lblPort.Size = new Size(38, 24);
            _txtAdbPort.Location = new Point(238, 53);
            _txtAdbPort.Size = new Size(52, 25);

            _lblPin.Location = new Point(296, 54);
            _lblPin.Size = new Size(42, 24);
            _txtCompanionPin.Location = new Point(340, 53);
            _txtCompanionPin.Size = new Size(70, 25);
        }
        else
        {
            _lblMode.Location = new Point(318, 16);
            _lblMode.Size = new Size(94, 24);
            _cmbMode.Location = new Point(16, 15);
            _cmbMode.Size = new Size(296, 26);

            _lblIp.Location = new Point(350, 54);
            _lblIp.Size = new Size(64, 24);
            _txtPhoneIp.Location = new Point(236, 53);
            _txtPhoneIp.Size = new Size(112, 25);

            _lblPort.Location = new Point(194, 54);
            _lblPort.Size = new Size(40, 24);
            _txtAdbPort.Location = new Point(140, 53);
            _txtAdbPort.Size = new Size(52, 25);

            _lblPin.Location = new Point(92, 54);
            _lblPin.Size = new Size(46, 24);
            _txtCompanionPin.Location = new Point(16, 53);
            _txtCompanionPin.Size = new Size(74, 25);
        }

        _lblMode.Text = Loc.Tr("روش اتصال:", "Mode:");
        _lblIp.Text = Loc.Tr("IP گوشی:", "Phone IP:");
        _lblPort.Text = Loc.Tr("پورت:", "Port:");
        _lblPin.Text = "PIN:";

        _updatingLanguage = true;
        try
        {
            var idx = Math.Clamp(_cmbMode.SelectedIndex >= 0 ? _cmbMode.SelectedIndex : (int)_settings.Mode, 0, 3);
            _cmbMode.Items.Clear();
            _cmbMode.Items.AddRange(GetModeItems());
            _cmbMode.SelectedIndex = idx;
            _cmbMode.Invalidate();
        }
        finally
        {
            _updatingLanguage = false;
        }

        _chkKeepInTray.Text = Loc.Tr(
            "هنگام بستن پنجره (×)، برنامه در سینی سیستم (Tray) فعال بماند",
            "Keep running in System Tray when closing window (X)");
        _chkAutoStart.Text = Loc.Tr(
            "با باز شدن برنامه، موتور پایش هوشمند خودکار روشن شود",
            "Auto-start Smart Monitor when launching the app");

        _btnWirelessPair.Text = Loc.Tr("اتصال بی‌سیم (QR / کد ۶ رقمی)", "Wireless Pair (QR / 6-Digit PIN)");
        _btnTestIp.Text = Loc.Tr("تست IP", "Check IP");
        _btnMinimizeTray.Text = Loc.Tr("ارسال به Tray", "Send to Tray");
        _btnForceRestore.Text = Loc.Tr("بازگردانی عادی", "Restore Proxy");
        _btnPrepareWifi.Text = Loc.Tr("Wi-Fi با USB", "Wi-Fi via USB");
        _btnInstallApk.Text = Loc.Tr("نصب اپ گوشی", "Install APK");
        _btnShortcut.Text = Loc.Tr("میانبر دسکتاپ", "Shortcut");

        if (en)
        {
            _btnWirelessPair.Location = new Point(16, 140);
            _btnTestIp.Location = new Point(226, 140);
            _btnMinimizeTray.Location = new Point(318, 140);
            _btnForceRestore.Location = new Point(22, 518);
            _btnPrepareWifi.Location = new Point(130, 518);
            _btnInstallApk.Location = new Point(238, 518);
            _btnShortcut.Location = new Point(346, 518);
        }
        else
        {
            _btnWirelessPair.Location = new Point(208, 140);
            _btnTestIp.Location = new Point(116, 140);
            _btnMinimizeTray.Location = new Point(16, 140);
            _btnForceRestore.Location = new Point(346, 518);
            _btnPrepareWifi.Location = new Point(238, 518);
            _btnInstallApk.Location = new Point(130, 518);
            _btnShortcut.Location = new Point(22, 518);
        }

        _trayShowItem.Text = Loc.Tr("نمایش پنجره برنامه", "Show Window");
        _trayExitItem.Text = Loc.Tr("خاموش و خروج کامل", "Stop & Exit");

        if (resetIdleTexts)
        {
            _lblPhoneValue.Text = Loc.Tr("در انتظار روشن شدن", "Waiting to start");
            _lblPhoneVpnValue.Text = Loc.Tr("نامشخص", "Unknown");
            _lblWinProxyValue.Text = Loc.Tr("خاموش (عادی)", "Off (Direct)");
            _lblIpValue.Text = Loc.Tr("تست نشده", "Not checked");
            UpdateUiState(
                Loc.Tr("خاموش — حالت عادی ویندوز", "Off — Direct Windows Connection"),
                Loc.Tr("همه ترافیک لپ‌تاپ مستقیم از اینترنت خودتان عبور می‌کند.", "All Windows traffic goes directly through your normal connection."));
        }
        else
        {
            if (_state == BridgeState.Monitoring)
            {
                _lblWinProxyValue.Text = Loc.Tr("خاموش (حالت انتظار عادی)", "Off (Standby / Direct)");
                UpdateUiState(
                    Loc.Tr("پایش هوشمند — در انتظار VPN گوشی", "Smart Monitor — Active"),
                    Loc.Tr("در حال پایش اتصال گوشی و VPN فعال...", "Monitoring phone & VPN status..."));
            }
            else if (_state == BridgeState.Connected)
            {
                var vpnName = _activeViaCompanion
                    ? Loc.Tr("اپ موبایل", "Mobile App")
                    : AdbBridgeService.FormatPackageDisplayName(_activeVpnPkg);
                _lblWinProxyValue.Text = Loc.Tr($"فعال (127.0.0.1:{_settings.LocalHttpPort})", $"Active (127.0.0.1:{_settings.LocalHttpPort})");
                UpdateUiState(
                    Loc.Tr($"روشن — متصل به {vpnName}", $"Active — Connected to {vpnName}"),
                    Loc.Tr("پایش خودکار فعال", "Smart Monitor Active"));
            }
            else
            {
                UpdateUiState();
            }
        }
    }

    private void UpdateUiState(string? title = null, string? subtitle = null)
    {
        var isStopping = _state == BridgeState.Stopping;

        _btnToggle.Enabled = !isStopping;
        _cmbMode.Enabled = _state == BridgeState.Off;
        _txtPhoneIp.Enabled = _state == BridgeState.Off;
        _txtAdbPort.Enabled = _state == BridgeState.Off;

        if (isStopping)
        {
            _btnToggle.Text = Loc.Tr("در حال خاموش کردن...", "Stopping...");
            _btnToggle.BackColor = AccentAmber;
            _statusBanner.BackColor = Color.FromArgb(66, 52, 24);
            _trayIcon.Icon = _iconBusy;
            _trayIcon.Text = Loc.Tr("VpnShare Bridge — در حال توقف", "VpnShare Bridge — Stopping");
            _trayToggleItem.Text = Loc.Tr("در حال توقف...", "Stopping...");
        }
        else if (_state == BridgeState.Connected)
        {
            _btnToggle.Text = Loc.Tr("خاموش کردن موتور هوشمند و بازگشت به حالت عادی", "Stop Smart Monitor & Restore Normal");
            _btnToggle.BackColor = AccentRed;
            _statusBanner.BackColor = Color.FromArgb(16, 68, 59);
            _trayIcon.Icon = _iconOn;
            _trayIcon.Text = Loc.Tr("VpnShare Bridge — متصل به VPN گوشی", "VpnShare Bridge — Connected");
            _trayToggleItem.Text = Loc.Tr("خاموش کردن موتور هوشمند", "Stop Smart Monitor");
        }
        else if (_state == BridgeState.Monitoring)
        {
            _btnToggle.Text = Loc.Tr("خاموش کردن موتور هوشمند و بازگشت به حالت عادی", "Stop Smart Monitor & Restore Normal");
            _btnToggle.BackColor = AccentRed;
            _statusBanner.BackColor = Color.FromArgb(30, 58, 95);
            _trayIcon.Icon = _iconBusy;
            _trayIcon.Text = Loc.Tr("VpnShare Bridge — در حال پایش VPN گوشی", "VpnShare Bridge — Monitoring");
            _trayToggleItem.Text = Loc.Tr("خاموش کردن موتور هوشمند", "Stop Smart Monitor");
        }
        else
        {
            _btnToggle.Text = Loc.Tr("روشن کردن موتور هوشمند VPN", "Start Smart VPN Monitor");
            _btnToggle.BackColor = AccentGreen;
            _statusBanner.BackColor = Color.FromArgb(38, 49, 68);
            _trayIcon.Icon = _iconOff;
            _trayIcon.Text = Loc.Tr("VpnShare Bridge — خاموش (عادی)", "VpnShare Bridge — Off (Direct)");
            _trayToggleItem.Text = Loc.Tr("روشن کردن موتور هوشمند", "Start Smart Monitor");
        }

        if (title is not null) _lblStateTitle.Text = title;
        if (subtitle is not null) _lblStateSubtitle.Text = subtitle;
    }

    private void LogOnce(string signature, string message)
    {
        if (string.Equals(_lastLogSignature, signature, StringComparison.Ordinal))
            return;
        _lastLogSignature = signature;
        AppendLog(message);
    }

    private void HideToTray()
    {
        Hide();
        _trayIcon.ShowBalloonTip(
            2000,
            "VpnShare Bridge",
            Loc.Tr("موتور هوشمند در سینی سیستم (کنار ساعت) فعال است.", "Smart Monitor is running in the system tray."),
            ToolTipIcon.Info);
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitApplication()
    {
        _exiting = true;
        Close();
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        if (_txtLog.InvokeRequired)
            _txtLog.BeginInvoke(() => AppendLogLine(line));
        else
            AppendLogLine(line);
    }

    private void AppendLogLine(string line)
    {
        _txtLog.AppendText(line);
        if (_txtLog.TextLength > 8000)
            _txtLog.Text = _txtLog.Text[^4000..];
    }

    private static Panel CreateCard(int x, int y, int width, int height)
    {
        var card = new Panel
        {
            Location = new Point(x, y),
            Size = new Size(width, height),
            BackColor = CardBg,
        };
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(CardBorder, 1);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };
        return card;
    }

    private static (Label KeyLabel, Label ValueLabel) AddStatusRow(Panel card, string caption, string initialValue, int y)
    {
        var lblKey = new Label
        {
            Text = caption,
            Location = new Point(300, y),
            Size = new Size(112, 20),
            ForeColor = TextMuted,
            Font = new Font("Segoe UI", 9f),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        var lblVal = new Label
        {
            Text = initialValue,
            Location = new Point(14, y),
            Size = new Size(282, 20),
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI Semibold", 9f),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        card.Controls.Add(lblKey);
        card.Controls.Add(lblVal);
        return (lblKey, lblVal);
    }

    private static Button CreateSecondaryButton(string text, int x, int y, int width, Color bg)
    {
        var btn = new Button
        {
            Text = text,
            Location = new Point(x, y),
            Size = new Size(width, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = bg,
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI", 8.5f),
            Cursor = Cursors.Hand,
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static Icon CreateStatusIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(15, 23, 42));
        g.FillEllipse(bgBrush, 1, 1, 30, 30);

        using var borderPen = new Pen(color, 3f);
        g.DrawEllipse(borderPen, 3, 3, 26, 26);

        using var dotBrush = new SolidBrush(color);
        g.FillEllipse(dotBrush, 9, 9, 14, 14);

        var hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
