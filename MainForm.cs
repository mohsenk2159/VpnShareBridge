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

    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _trayToggleItem;
    private readonly Icon _iconOff;
    private readonly Icon _iconOn;
    private readonly Icon _iconBusy;

    private readonly Panel _statusBanner;
    private readonly Label _lblStateTitle;
    private readonly Label _lblStateSubtitle;
    private readonly Label _lblPhoneValue;
    private readonly Label _lblPhoneVpnValue;
    private readonly Label _lblWinProxyValue;
    private readonly Label _lblIpValue;

    private readonly Button _btnToggle;
    private readonly ComboBox _cmbMode;
    private readonly TextBox _txtPhoneIp;
    private readonly TextBox _txtAdbPort;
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
        RightToLeft = RightToLeft.Yes;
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
        var lblHeader = new Label
        {
            Text = "VpnShare Bridge",
            Font = new Font("Segoe UI Semibold", 15f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Location = new Point(22, 16),
            Size = new Size(426, 30),
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
        };
        var lblSubHeader = new Label
        {
            Text = "موتور هوشمند اتصال لپ‌تاپ به هر VPN فعال گوشی",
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
            Text = "خاموش — حالت عادی ویندوز",
            Font = new Font("Segoe UI Semibold", 11.5f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Location = new Point(12, 6),
            Size = new Size(374, 24),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _lblStateSubtitle = new Label
        {
            Text = "همه ترافیک لپ‌تاپ مستقیم از اینترنت خودتان عبور می‌کند.",
            Font = new Font("Segoe UI", 8.5f),
            ForeColor = TextMuted,
            Location = new Point(12, 31),
            Size = new Size(374, 30),
            TextAlign = ContentAlignment.TopLeft,
        };
        _statusBanner.Controls.Add(_lblStateTitle);
        _statusBanner.Controls.Add(_lblStateSubtitle);

        _lblPhoneValue = AddStatusRow(statusCard, "اتصال گوشی:", "در انتظار روشن شدن", 86);
        _lblPhoneVpnValue = AddStatusRow(statusCard, "VPN گوشی:", "نامشخص", 110);
        _lblWinProxyValue = AddStatusRow(statusCard, "پراکسی ویندوز:", "خاموش (عادی)", 134);
        _lblIpValue = AddStatusRow(statusCard, "آی‌پی فعلی:", "تست نشده", 158);
        statusCard.Controls.Add(_statusBanner);

        // Primary Toggle Button
        _btnToggle = new Button
        {
            Text = "روشن کردن موتور هوشمند VPN",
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
        var lblMode = new Label
        {
            Text = "روش اتصال:",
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
            TextRenderer.DrawText(e.Graphics, text, e.Font ?? Font, e.Bounds, fg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.RightToLeft);
        };
        _cmbMode.Items.AddRange(new object[]
        {
            "خودکار (USB / Wi-Fi ADB / اپ موبایل)",
            "فقط بی‌سیم (Wi-Fi ADB)",
            "فقط کابل USB",
            "فقط اپ همراه موبایل (بدون ADB)",
        });
        _cmbMode.SelectedIndex = Math.Clamp((int)_settings.Mode, 0, _cmbMode.Items.Count - 1);
        _cmbMode.SelectedIndexChanged += (_, _) =>
        {
            _settings.Mode = (ConnectionMode)_cmbMode.SelectedIndex;
            _settings.Save();
        };

        var lblIp = new Label
        {
            Text = "IP گوشی:",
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
        var lblPort = new Label
        {
            Text = "پورت:",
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
        var lblPin = new Label
        {
            Text = "PIN اپ:",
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
            Text = "هنگام بستن پنجره (×)، برنامه در سینی سیستم (Tray) فعال بماند",
            Checked = _settings.KeepInTrayOnClose,
            Location = new Point(16, 86),
            Size = new Size(396, 22),
            ForeColor = TextMuted,
            RightToLeft = RightToLeft.Yes,
        };
        _chkKeepInTray.CheckedChanged += (_, _) =>
        {
            _settings.KeepInTrayOnClose = _chkKeepInTray.Checked;
            _settings.Save();
        };

        _chkAutoStart = new CheckBox
        {
            Text = "با باز شدن برنامه، موتور پایش هوشمند خودکار روشن شود",
            Checked = _settings.AutoStartMonitor,
            Location = new Point(16, 112),
            Size = new Size(396, 22),
            ForeColor = TextMuted,
            RightToLeft = RightToLeft.Yes,
        };
        _chkAutoStart.CheckedChanged += (_, _) =>
        {
            _settings.AutoStartMonitor = _chkAutoStart.Checked;
            _settings.Save();
        };

        _btnWirelessPair = CreateSecondaryButton("اتصال بی‌سیم (QR / کد ۶ رقمی)", 208, 140, 204, AccentBlue);
        _btnWirelessPair.Click += (_, _) => BeginInvoke(() => _ = OpenWirelessPairDialogAsync());

        _btnTestIp = CreateSecondaryButton("تست IP", 116, 140, 84, Color.FromArgb(51, 65, 85));
        _btnTestIp.Click += async (_, _) => await TestPublicIpAsync();

        _btnMinimizeTray = CreateSecondaryButton("ارسال به Tray", 16, 140, 92, Color.FromArgb(51, 65, 85));
        _btnMinimizeTray.Click += (_, _) => HideToTray();

        settingsCard.Controls.AddRange(new Control[]
        {
            lblMode, _cmbMode, lblIp, _txtPhoneIp, lblPort, _txtAdbPort, lblPin, _txtCompanionPin,
            _chkKeepInTray, _chkAutoStart, _btnWirelessPair, _btnTestIp, _btnMinimizeTray
        });

        // Utility row (4 compact buttons across 426px)
        _btnForceRestore = CreateSecondaryButton("بازگردانی عادی", 346, 518, 102, Color.FromArgb(71, 85, 105));
        _btnForceRestore.Click += async (_, _) => await ForceRestoreFromUiAsync();

        _btnPrepareWifi = CreateSecondaryButton("Wi-Fi با USB", 238, 518, 100, Color.FromArgb(71, 85, 105));
        _btnPrepareWifi.Click += async (_, _) => await PrepareWifiFromUiAsync();

        _btnInstallApk = CreateSecondaryButton("نصب اپ گوشی", 130, 518, 100, Color.FromArgb(71, 85, 105));
        _btnInstallApk.Click += async (_, _) => await InstallCompanionApkFromUiAsync();

        _btnShortcut = CreateSecondaryButton("میانبر دسکتاپ", 22, 518, 100, Color.FromArgb(71, 85, 105));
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
            RightToLeft = RightToLeft.Yes,
        };

        Controls.AddRange(new Control[]
        {
            lblHeader, lblSubHeader, statusCard, _btnToggle, settingsCard,
            _btnForceRestore, _btnPrepareWifi, _btnInstallApk, _btnShortcut, _txtLog
        });

        // Tray Icon
        var trayMenu = new ContextMenuStrip { RightToLeft = RightToLeft.Yes };
        var showItem = new ToolStripMenuItem("نمایش پنجره برنامه");
        showItem.Click += (_, _) => RestoreFromTray();
        _trayToggleItem = new ToolStripMenuItem("روشن کردن موتور هوشمند");
        _trayToggleItem.Click += async (_, _) => await ToggleAsync();
        var exitItem = new ToolStripMenuItem("خاموش و خروج کامل");
        exitItem.Click += (_, _) => ExitApplication();
        trayMenu.Items.AddRange(new ToolStripItem[] { showItem, _trayToggleItem, new ToolStripSeparator(), exitItem });

        _trayIcon = new NotifyIcon
        {
            Icon = _iconOff,
            Text = "VpnShare Bridge — خاموش (عادی)",
            ContextMenuStrip = trayMenu,
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        _activateWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => BeginInvoke(RestoreFromTray),
            state: null,
            millisecondsTimeOutInterval: -1,
            executeOnlyOnce: false);

        AppendLog("موتور هوشمند آماده است. هر VPN فعالی روی گوشی را به‌صورت خودکار پیدا و متصل می‌کند.");
        if (recoveredLeftover)
            AppendLog("تنظیمات پراکسی باقی‌مانده از اجرای قبلی با موفقیت به حالت عادی بازگردانده شد.");

        UpdateUiState();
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
            UpdateUiState("پایش هوشمند فعال — در حال جستجوی گوشی...", "به‌محض روشن شدن هر VPN روی گوشی، خودکار متصل می‌شود.");
            LogOnce("start", $"موتور هوشمند در حالت {_settings.Mode} روشن شد.");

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
            UpdateUiState("در حال خاموش کردن موتور هوشمند...", "بازگردانی تنظیمات عادی ویندوز");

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

            _lblPhoneValue.Text = "قطع شده";
            _lblPhoneValue.ForeColor = TextMuted;
            _lblPhoneVpnValue.Text = "غیرفعال در لپ‌تاپ";
            _lblPhoneVpnValue.ForeColor = TextMuted;
            _lblWinProxyValue.Text = "خاموش (عادی)";
            _lblWinProxyValue.ForeColor = TextMuted;
            _lblIpValue.Text = "حالت مستقیم";
            _lblIpValue.ForeColor = TextMuted;

            UpdateUiState("خاموش — حالت عادی ویندوز", "همه تنظیمات به حالت نرمال برگشت.");
            AppendLog("[OK] موتور هوشمند خاموش شد و اینترنت ویندوز به حالت عادی برگشت.");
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
                    throw adbError ?? new InvalidOperationException("گوشی متصل نیست.");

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
                        ? $"رله داخلی، پورت {status.ActiveSocksPort}"
                        : $"پورت {status.ActiveSocksPort}";

                    BeginInvoke(() =>
                    {
                        if (_state != BridgeState.Connected) return;
                        ApplyPhoneStatus(status);
                        _lblWinProxyValue.Text = $"فعال (127.0.0.1:{_settings.LocalHttpPort})";
                        _lblWinProxyValue.ForeColor = AccentGreen;
                        UpdateUiState($"روشن — متصل به {vpnName}", $"پایش خودکار فعال • {status.TransportLabel}");
                        if (vpnChanged)
                        {
                            LogOnce($"connected:{status.ActiveVpnPackage}:{status.ActiveSocksPort}:{status.UsedFallbackRelay}",
                                $"[OK] متصل شد به {vpnName} ({modeInfo}) از طریق {status.TransportLabel}.");
                            if (!Visible)
                                _trayIcon.ShowBalloonTip(2000, "VpnShare Bridge", $"متصل به {vpnName}", ToolTipIcon.Info);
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

                    var msg = status.WarningMessage ?? "در انتظار روشن شدن VPN روی گوشی...";
                    BeginInvoke(() =>
                    {
                        if (_state is BridgeState.Off or BridgeState.Stopping) return;
                        ApplyPhoneStatus(status);
                        _lblWinProxyValue.Text = "خاموش (حالت انتظار عادی)";
                        _lblWinProxyValue.ForeColor = TextMuted;
                        if (wasConnected)
                        {
                            _lblIpValue.Text = "حالت مستقیم";
                            _lblIpValue.ForeColor = TextMuted;
                            if (!Visible)
                                _trayIcon.ShowBalloonTip(2000, "VpnShare Bridge", "VPN گوشی قطع شد؛ اینترنت به حالت عادی برگشت.", ToolTipIcon.Warning);
                        }
                        UpdateUiState("پایش هوشمند — در انتظار VPN گوشی", $"{status.TransportLabel} • {msg}");
                        LogOnce($"standby:{status.ActiveVpnPackage}:{msg}",
                            $"[WAIT] {msg} اینترنت لپ‌تاپ در حالت عادی است.");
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
                    _lblPhoneValue.Text = "در انتظار گوشی...";
                    _lblPhoneValue.ForeColor = AccentAmber;
                    _lblPhoneVpnValue.Text = "نامشخص";
                    _lblPhoneVpnValue.ForeColor = TextMuted;
                    _lblWinProxyValue.Text = "خاموش (حالت انتظار عادی)";
                    _lblWinProxyValue.ForeColor = TextMuted;
                    if (wasConnected)
                    {
                        _lblIpValue.Text = "حالت مستقیم";
                        _lblIpValue.ForeColor = TextMuted;
                    }
                    UpdateUiState("پایش هوشمند — در انتظار اتصال گوشی", ex.Message);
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
                throw new InvalidOperationException("اپ موبایل در وای‌فای پاسخ نداد. اگر VPN گوشی روشن است گزینه «Bypass LAN» را در VPN روشن کنید یا حالت برنامه را روی «هوشمند خودکار» بگذارید.");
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
                _lblPhoneValue.Text = $"اپ موبایل ({companion.Name} • {companion.Ip})";
                _lblPhoneValue.ForeColor = AccentGreen;
                _lblPhoneVpnValue.Text = "خاموش — VPN را در گوشی روشن کنید";
                _lblPhoneVpnValue.ForeColor = AccentAmber;
                _lblWinProxyValue.Text = "خاموش (حالت انتظار عادی)";
                _lblWinProxyValue.ForeColor = TextMuted;
                _txtPhoneIp.Text = companion.Ip;
                if (wasConnected)
                {
                    _lblIpValue.Text = "حالت مستقیم";
                    _lblIpValue.ForeColor = TextMuted;
                }
                UpdateUiState("اپ موبایل متصل — در انتظار VPN گوشی", $"{companion.Name} ({companion.Ip}:{companion.SocksPort})");
                LogOnce($"comp-wait-vpn:{companion.Ip}", "[WAIT] اپ همراه گوشی متصل شد؛ در انتظار روشن شدن VPN روی گوشی.");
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
                ? "کد اتصال (PIN) اپ موبایل را در کادر «کد اپ» وارد کنید."
                : "پورت اپ همراه موبایل پاسخ نداد.";

            BeginInvoke(() =>
            {
                if (_state is BridgeState.Off or BridgeState.Stopping) return;
                _lblPhoneValue.Text = $"اپ موبایل ({companion.Name} • {companion.Ip})";
                _lblPhoneValue.ForeColor = AccentAmber;
                _lblPhoneVpnValue.Text = needsPin ? "نیاز به کد PIN صحیح" : "خطای اتصال به پورت اپ";
                _lblPhoneVpnValue.ForeColor = AccentRed;
                _lblWinProxyValue.Text = "خاموش (حالت انتظار عادی)";
                _lblWinProxyValue.ForeColor = TextMuted;
                _txtPhoneIp.Text = companion.Ip;
                UpdateUiState("نیاز به کد اتصال اپ موبایل", reason);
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
            _lblPhoneValue.Text = $"اپ موبایل ({companion.Name} • {companion.Ip})";
            _lblPhoneValue.ForeColor = AccentGreen;
            _lblPhoneVpnValue.Text = $"VPN فعال (از طریق اپ موبایل، پورت {companion.SocksPort})";
            _lblPhoneVpnValue.ForeColor = AccentGreen;
            _lblWinProxyValue.Text = $"فعال (127.0.0.1:{_settings.LocalHttpPort})";
            _lblWinProxyValue.ForeColor = AccentGreen;
            _txtPhoneIp.Text = companion.Ip;
            UpdateUiState($"روشن — متصل از طریق اپ موبایل ({companion.Name})", $"بدون نیاز به ADB • {companion.Ip}:{companion.SocksPort}");
            if (switched)
            {
                LogOnce($"comp-ok:{companion.Ip}:{companion.SocksPort}",
                    $"[OK] متصل شد به اپ همراه موبایل ({companion.Name} - {companion.Ip}:{companion.SocksPort}).");
                if (!Visible)
                    _trayIcon.ShowBalloonTip(2000, "VpnShare Bridge", $"متصل از طریق اپ موبایل ({companion.Name})", ToolTipIcon.Info);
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
            MessageBox.Show(this, $"فایل نصبی اپ موبایل کنار برنامه پیدا نشد:\n{apkPath}", "فایل پیدا نشد", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _btnInstallApk.Enabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var target = await _adbService.InstallCompanionApkAsync(_settings, apkPath, cts.Token);
            AppendLog($"[OK] اپلیکیشن همراه موبایل با موفقیت روی {target} نصب شد.");
            MessageBox.Show(
                this,
                $"اپلیکیشن «VpnShare Bridge» با موفقیت روی گوشی ({target}) نصب شد.\nحالا می‌توانید از آن بدون نیاز به کابل و بدون Developer Options استفاده کنید.",
                "نصب موفق",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] {ex.Message}");
            MessageBox.Show(this, ex.Message, "خطا در نصب اپ موبایل", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                ? $"{vpnName} فعال (رله داخلی، پورت {status.ActiveSocksPort})"
                : $"{vpnName} فعال (پورت {status.ActiveSocksPort})";
            _lblPhoneVpnValue.ForeColor = AccentGreen;
        }
        else if (status.IsPhoneVpnActive)
        {
            _lblPhoneVpnValue.Text = $"{vpnName} فعال (در حال آماده‌سازی)";
            _lblPhoneVpnValue.ForeColor = AccentAmber;
        }
        else
        {
            _lblPhoneVpnValue.Text = "خاموش — در انتظار روشن شدن VPN";
            _lblPhoneVpnValue.ForeColor = AccentAmber;
        }
    }

    private async Task TestPublicIpAsync(bool silentWhenFail = false)
    {
        _btnTestIp.Enabled = false;
        _lblIpValue.Text = "در حال بررسی...";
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
            AppendLog($"IP خروجی فعلی: {ip}{geoText}");
        }
        catch (Exception ex)
        {
            _lblIpValue.Text = "خطا در بررسی IP";
            _lblIpValue.ForeColor = AccentRed;
            if (!silentWhenFail)
                AppendLog($"[WARN] تست IP ناموفق بود: {ex.Message}");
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

        AppendLog($"[OK] جفت‌سازی بی‌سیم با {pairForm.ConnectedTarget ?? $"{_settings.PhoneIp}:{_settings.AdbPort}"} انجام شد.");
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
            AppendLog($"[OK] حالت بی‌سیم روی {ip}:{_settings.AdbPort} فعال شد. می‌توانید کابل USB را جدا کنید.");
            MessageBox.Show(
                this,
                $"اتصال بی‌سیم روی {ip}:{_settings.AdbPort} فعال و آماده شد.\nاکنون می‌توانید کابل USB را جدا کنید.",
                "آماده‌سازی Wi-Fi",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[ERROR] {ex.Message}");
            MessageBox.Show(this, ex.Message, "آماده‌سازی Wi-Fi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
        _lblWinProxyValue.Text = "خاموش (عادی)";
        _lblWinProxyValue.ForeColor = TextMuted;
        UpdateUiState("خاموش — حالت عادی ویندوز", "تنظیمات پراکسی ویندوز به اجبار پاک‌سازی شد.");
        AppendLog("[OK] بازگردانی اجباری انجام شد. تنظیمات پراکسی ویندوز عادی است.");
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
                ?? throw new InvalidOperationException("WScript.Shell در دسترس نیست.");
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = exePath;
            shortcut.WorkingDirectory = workDir;
            shortcut.Description = "VpnShare Bridge - موتور هوشمند اتصال به VPN گوشی";
            shortcut.IconLocation = $"{exePath},0";
            shortcut.Save();
            Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);

            AppendLog($"[OK] میانبر روی دسکتاپ ساخته شد: {shortcutPath}");
            MessageBox.Show(this, "میانبر «VpnShare Bridge» روی دسکتاپ ساخته شد.", "ساخت میانبر", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"خطا در ساخت میانبر: {ex.Message}", "خطا", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
        _settings.Save();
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
            _btnToggle.Text = "در حال خاموش کردن...";
            _btnToggle.BackColor = AccentAmber;
            _statusBanner.BackColor = Color.FromArgb(66, 52, 24);
            _trayIcon.Icon = _iconBusy;
            _trayIcon.Text = "VpnShare Bridge — در حال توقف";
            _trayToggleItem.Text = "در حال توقف...";
        }
        else if (_state == BridgeState.Connected)
        {
            _btnToggle.Text = "خاموش کردن موتور هوشمند و بازگشت به حالت عادی";
            _btnToggle.BackColor = AccentRed;
            _statusBanner.BackColor = Color.FromArgb(16, 68, 59);
            _trayIcon.Icon = _iconOn;
            _trayIcon.Text = "VpnShare Bridge — متصل به VPN گوشی";
            _trayToggleItem.Text = "خاموش کردن موتور هوشمند";
        }
        else if (_state == BridgeState.Monitoring)
        {
            _btnToggle.Text = "خاموش کردن موتور هوشمند و بازگشت به حالت عادی";
            _btnToggle.BackColor = AccentRed;
            _statusBanner.BackColor = Color.FromArgb(30, 58, 95);
            _trayIcon.Icon = _iconBusy;
            _trayIcon.Text = "VpnShare Bridge — در حال پایش VPN گوشی";
            _trayToggleItem.Text = "خاموش کردن موتور هوشمند";
        }
        else
        {
            _btnToggle.Text = "روشن کردن موتور هوشمند VPN";
            _btnToggle.BackColor = AccentGreen;
            _statusBanner.BackColor = Color.FromArgb(38, 49, 68);
            _trayIcon.Icon = _iconOff;
            _trayIcon.Text = "VpnShare Bridge — خاموش (عادی)";
            _trayToggleItem.Text = "روشن کردن موتور هوشمند";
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
        _trayIcon.ShowBalloonTip(2000, "VpnShare Bridge", "موتور هوشمند در سینی سیستم (کنار ساعت) فعال است.", ToolTipIcon.Info);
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

    private static Label AddStatusRow(Panel card, string caption, string initialValue, int y)
    {
        var lblKey = new Label
        {
            Text = caption,
            Location = new Point(304, y),
            Size = new Size(108, 20),
            ForeColor = TextMuted,
            Font = new Font("Segoe UI", 9f),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        var lblVal = new Label
        {
            Text = initialValue,
            Location = new Point(14, y),
            Size = new Size(286, 20),
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI Semibold", 9f),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        card.Controls.Add(lblKey);
        card.Controls.Add(lblVal);
        return lblVal;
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
