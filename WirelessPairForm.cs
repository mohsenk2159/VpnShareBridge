using System.Security.Cryptography;
using VpnShareBridge.Services;
using QRCoder;

namespace VpnShareBridge;

public sealed class WirelessPairForm : Form
{
    private static readonly Color BgDark = Color.FromArgb(15, 23, 42);
    private static readonly Color CardBg = Color.FromArgb(30, 41, 59);
    private static readonly Color TextPrimary = Color.FromArgb(248, 250, 252);
    private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);
    private static readonly Color AccentGreen = Color.FromArgb(16, 185, 129);
    private static readonly Color AccentBlue = Color.FromArgb(59, 130, 246);
    private static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);
    private static readonly Color AccentRed = Color.FromArgb(225, 29, 72);
    private static readonly Color InputBg = Color.FromArgb(15, 23, 42);

    private readonly AppSettings _settings;
    private readonly AdbBridgeService _adbService;
    private readonly CancellationTokenSource _cts = new();

    private readonly TabControl _tabs;
    private readonly PictureBox _qrBox;
    private readonly Label _lblQrStatus;
    private readonly Button _btnRegenerateQr;

    private readonly Label _lblMdnsCodeStatus;
    private readonly TextBox _txtPairEndpoint;
    private readonly TextBox _txtPairCode;
    private readonly Button _btnPairWithCode;

    private string _qrServiceName = string.Empty;
    private string _qrPassword = string.Empty;
    private HashSet<string> _baselinePairingInstances = new(StringComparer.Ordinal);
    private bool _pairingInProgress;
    private bool _endpointManuallyEdited;
    private Bitmap? _qrBitmap;

    public string? ConnectedTarget { get; private set; }

    public WirelessPairForm(AppSettings settings, AdbBridgeService adbService)
    {
        _settings = settings;
        _adbService = adbService;

        var en = Loc.IsEnglish;
        Text = Loc.Tr("اتصال بی‌سیم بدون کابل (Wi-Fi Pairing)", "Wireless Pairing (No USB Cable)");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = BgDark;
        ForeColor = TextPrimary;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(440, 505);
        RightToLeft = en ? RightToLeft.No : RightToLeft.Yes;
        RightToLeftLayout = false;

        var lblTitle = new Label
        {
            Text = Loc.Tr("جفت‌سازی بی‌سیم گوشی بدون نیاز به کابل USB", "Pair Android Wirelessly Without a USB Cable"),
            Font = new Font("Segoe UI Semibold", 11.5f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Location = new Point(18, 12),
            Size = new Size(404, 26),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        var lblSteps = new Label
        {
            Text = Loc.Tr(
                "در گوشی وارد Settings ← Developer options ← Wireless debugging شوید و دکمه بالای صفحه را روشن کنید.",
                "On your phone go to Settings -> Developer options -> Wireless debugging and turn it ON."),
            Font = new Font("Segoe UI", 8.5f),
            ForeColor = TextMuted,
            Location = new Point(18, 38),
            Size = new Size(404, 34),
            TextAlign = ContentAlignment.TopLeft,
        };

        _tabs = new TabControl
        {
            Location = new Point(18, 76),
            Size = new Size(404, 416),
        };

        // Tab 1: QR Code
        var tabQr = new TabPage(Loc.Tr("اسکن QR Code (سریع)", "Scan QR Code (Fast)"))
        {
            BackColor = CardBg,
            ForeColor = TextPrimary,
        };

        var lblQrHint = new Label
        {
            Text = Loc.Tr(
                "⚠️ با دوربین عادی اسکن نکنید! داخل خود Wireless debugging روی «Pair device with QR code» بزنید و اسکن کنید:",
                "Do NOT use the normal camera! Inside Wireless debugging tap \"Pair device with QR code\" and scan:"),
            Font = new Font("Segoe UI", 8.8f),
            ForeColor = TextPrimary,
            Location = new Point(14, 8),
            Size = new Size(368, 44),
            TextAlign = ContentAlignment.TopLeft,
        };

        var qrHolder = new Panel
        {
            Location = new Point(88, 54),
            Size = new Size(220, 220),
            BackColor = Color.White,
            Padding = new Padding(8),
        };
        _qrBox = new PictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.White,
        };
        qrHolder.Controls.Add(_qrBox);

        _lblQrStatus = new Label
        {
            Text = Loc.Tr("در انتظار اسکن QR توسط گوشی...", "Waiting for phone to scan QR code..."),
            Font = new Font("Segoe UI", 9f),
            ForeColor = AccentAmber,
            Location = new Point(14, 286),
            Size = new Size(368, 42),
            TextAlign = ContentAlignment.MiddleCenter,
        };

        _btnRegenerateQr = new Button
        {
            Text = Loc.Tr("ساخت QR جدید", "Regenerate QR"),
            Location = new Point(122, 334),
            Size = new Size(152, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(51, 65, 85),
            ForeColor = TextPrimary,
            Cursor = Cursors.Hand,
        };
        _btnRegenerateQr.FlatAppearance.BorderSize = 0;
        _btnRegenerateQr.Click += async (_, _) => await GenerateFreshQrAsync();

        tabQr.Controls.AddRange(new Control[] { lblQrHint, qrHolder, _lblQrStatus, _btnRegenerateQr });

        // Tab 2: 6-digit pairing code
        var tabCode = new TabPage(Loc.Tr("کد ۶ رقمی (Pairing Code)", "6-Digit Pairing Code"))
        {
            BackColor = CardBg,
            ForeColor = TextPrimary,
        };

        var lblCodeHint = new Label
        {
            Text = Loc.Tr(
                "داخل Wireless debugging روی «Pair device with pairing code» بزنید و تا پنجره کد روی گوشی باز است، کد ۶ رقمی را پایین وارد کنید (IP و پورت خودکار پیدا می‌شود):",
                "Tap \"Pair device with pairing code\" inside Wireless debugging and enter the 6-digit code below while the dialog stays open on your phone (IP & port are auto-discovered):"),
            Font = new Font("Segoe UI", 8.8f),
            ForeColor = TextPrimary,
            Location = new Point(16, 12),
            Size = new Size(364, 62),
            TextAlign = ContentAlignment.TopLeft,
        };

        _lblMdnsCodeStatus = new Label
        {
            Text = Loc.Tr("در حال جستجوی گوشی در وای‌فای (mDNS)...", "Searching for phone on Wi-Fi (mDNS)..."),
            Font = new Font("Segoe UI", 9f),
            ForeColor = AccentAmber,
            Location = new Point(16, 84),
            Size = new Size(364, 38),
            TextAlign = ContentAlignment.MiddleLeft,
        };

        var lblPairCode = new Label
        {
            Text = Loc.Tr("کد ۶ رقمی جفت‌سازی:", "6-Digit Pairing Code:"),
            Location = new Point(en ? 16 : 236, 136),
            Size = new Size(144, 26),
            ForeColor = TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _txtPairCode = new TextBox
        {
            Location = new Point(en ? 170 : 20, 134),
            Size = new Size(210, 30),
            BackColor = InputBg,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI Semibold", 13f, FontStyle.Bold),
            RightToLeft = RightToLeft.No,
            TextAlign = HorizontalAlignment.Center,
            MaxLength = 10,
            PlaceholderText = Loc.Tr("مثال: 482913", "e.g. 482913"),
        };

        var lblEndpoint = new Label
        {
            Text = Loc.Tr("آدرس IP:Port گوشی:", "Phone IP:Port:"),
            Location = new Point(en ? 16 : 206, 182),
            Size = new Size(174, 24),
            ForeColor = TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _txtPairEndpoint = new TextBox
        {
            Location = new Point(en ? 200 : 20, 180),
            Size = new Size(180, 26),
            BackColor = InputBg,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            RightToLeft = RightToLeft.No,
            TextAlign = HorizontalAlignment.Center,
            PlaceholderText = "192.168.x.x:xxxxx",
        };
        _txtPairEndpoint.KeyPress += (_, _) => _endpointManuallyEdited = true;

        _btnPairWithCode = new Button
        {
            Text = Loc.Tr("جفت‌سازی و اتصال بی‌سیم", "Pair & Connect Wirelessly"),
            Location = new Point(20, 232),
            Size = new Size(360, 44),
            FlatStyle = FlatStyle.Flat,
            BackColor = AccentGreen,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold),
            Cursor = Cursors.Hand,
        };
        _btnPairWithCode.FlatAppearance.BorderSize = 0;
        _btnPairWithCode.Click += async (_, _) => await PairUsingCodeAsync();

        var lblManualNote = new Label
        {
            Text = Loc.Tr(
                "نکته: اگر گوشی خودکار پیدا نشد، IP و Port نمایش‌داده‌شده در پنجره Pairing گوشی را بالا وارد کنید.",
                "Tip: If your phone isn't auto-discovered, type the IP:Port shown inside the phone's pairing popup above."),
            Font = new Font("Segoe UI", 8f),
            ForeColor = TextMuted,
            Location = new Point(16, 294),
            Size = new Size(364, 44),
            TextAlign = ContentAlignment.TopLeft,
        };

        tabCode.Controls.AddRange(new Control[]
        {
            lblCodeHint, _lblMdnsCodeStatus, lblPairCode, _txtPairCode,
            lblEndpoint, _txtPairEndpoint, _btnPairWithCode, lblManualNote
        });

        _tabs.TabPages.Add(tabQr);
        _tabs.TabPages.Add(tabCode);

        Controls.AddRange(new Control[] { lblTitle, lblSteps, _tabs });
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await GenerateFreshQrAsync();
        _ = PollMdnsLoopAsync(_cts.Token);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts.Cancel();
            _cts.Dispose();
            _qrBitmap?.Dispose();
        }
        base.Dispose(disposing);
    }

    private async Task GenerateFreshQrAsync()
    {
        try
        {
            var existing = await _adbService.GetMdnsServicesAsync(_settings, _cts.Token);
            _baselinePairingInstances = existing
                .Where(s => s.ServiceType.StartsWith("_adb-tls-pairing", StringComparison.OrdinalIgnoreCase))
                .Select(s => $"{s.InstanceName}@{s.Ip}:{s.Port}")
                .ToHashSet(StringComparer.Ordinal);
        }
        catch
        {
            _baselinePairingInstances.Clear();
        }

        _qrServiceName = "studio-" + RandomToken(10);
        _qrPassword = RandomToken(12);
        var payload = $"WIFI:T:ADB;S:{_qrServiceName};P:{_qrPassword};;";

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var qrCode = new PngByteQRCode(data);
        var pngBytes = qrCode.GetGraphic(8);

        using var ms = new MemoryStream(pngBytes);
        var freshBmp = new Bitmap(ms);

        void ApplyQrToUi()
        {
            if (IsDisposed)
            {
                freshBmp.Dispose();
                return;
            }
            _qrBox.Image = freshBmp;
            _qrBitmap?.Dispose();
            _qrBitmap = freshBmp;

            _lblQrStatus.Text = Loc.Tr("در انتظار اسکن QR توسط گوشی...", "Waiting for phone to scan QR code...");
            _lblQrStatus.ForeColor = AccentAmber;
        }

        if (InvokeRequired)
            BeginInvoke(ApplyQrToUi);
        else
            ApplyQrToUi();
    }

    private async Task PollMdnsLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var services = await _adbService.GetMdnsServicesAsync(_settings, ct);
                var pairingServices = services
                    .Where(s => s.ServiceType.StartsWith("_adb-tls-pairing", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (pairingServices.Count > 0 && !_pairingInProgress)
                {
                    var selectedTab = 0;
                    if (!IsDisposed)
                        Invoke(() => selectedTab = _tabs.SelectedIndex);

                    // Check for QR pairing match first when on QR tab.
                    if (selectedTab == 0)
                    {
                        var qrMatch = pairingServices.FirstOrDefault(s =>
                            s.InstanceName.Contains(_qrServiceName, StringComparison.OrdinalIgnoreCase))
                            ?? pairingServices.FirstOrDefault(s =>
                                !_baselinePairingInstances.Contains($"{s.InstanceName}@{s.Ip}:{s.Port}"));

                        if (qrMatch is not null)
                        {
                            await ExecutePairingAsync(qrMatch.Ip, qrMatch.Port, _qrPassword, isQr: true, ct);
                            if (ConnectedTarget is not null)
                                break;
                        }
                    }

                    // Update Pairing Code tab endpoint automatically.
                    var latest = pairingServices[^1];
                    BeginInvoke(() =>
                    {
                        if (IsDisposed) return;
                        _lblMdnsCodeStatus.Text = Loc.Tr(
                            $"گوشی پیدا شد: {latest.Ip}:{latest.Port} — کد ۶ رقمی را وارد کنید.",
                            $"Phone discovered at {latest.Ip}:{latest.Port} — enter 6-digit code.");
                        _lblMdnsCodeStatus.ForeColor = AccentGreen;
                        if (!_endpointManuallyEdited)
                            _txtPairEndpoint.Text = $"{latest.Ip}:{latest.Port}";
                    });
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Retry on next tick.
            }

            try
            {
                await Task.Delay(600, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task PairUsingCodeAsync()
    {
        var rawEndpoint = _txtPairEndpoint.Text.Trim();
        var code = _txtPairCode.Text.Trim();

        if (string.IsNullOrWhiteSpace(rawEndpoint))
        {
            MessageBox.Show(
                this,
                Loc.Tr(
                    "هنوز آدرس IP:Port گوشی پیدا نشد. مطمئن شوید گزینه Pair device with pairing code روی گوشی باز است یا آدرس را دستی وارد کنید.",
                    "Phone IP:Port not discovered yet. Keep \"Pair device with pairing code\" open on your phone or enter IP:Port manually."),
                Loc.Tr("آدرس نامشخص", "Missing Endpoint"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        var colon = rawEndpoint.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(rawEndpoint[(colon + 1)..], out var pairPort) || pairPort is <= 0 or > 65535)
        {
            MessageBox.Show(
                this,
                Loc.Tr("فرمت آدرس باید به شکل IP:Port باشد (مثال: 192.168.1.98:37123).", "Address format must be IP:Port (example: 192.168.1.98:37123)."),
                Loc.Tr("فرمت نادرست", "Invalid Format"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (code.Length < 4)
        {
            MessageBox.Show(
                this,
                Loc.Tr("لطفاً کد عددی نمایش‌داده‌شده روی گوشی را وارد کنید.", "Please enter the numeric pairing code shown on your phone."),
                Loc.Tr("کد ناقص", "Invalid Code"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        var ip = rawEndpoint[..colon].Trim('[', ']');
        await ExecutePairingAsync(ip, pairPort, code, isQr: false, _cts.Token);
    }

    private async Task ExecutePairingAsync(string ip, int pairPort, string password, bool isQr, CancellationToken ct)
    {
        if (_pairingInProgress)
            return;
        _pairingInProgress = true;

        BeginInvoke(() =>
        {
            if (IsDisposed) return;
            _btnPairWithCode.Enabled = false;
            _btnRegenerateQr.Enabled = false;
            var targetLbl = isQr ? _lblQrStatus : _lblMdnsCodeStatus;
            targetLbl.Text = Loc.Tr($"در حال جفت‌سازی با {ip}:{pairPort}...", $"Pairing with {ip}:{pairPort}...");
            targetLbl.ForeColor = AccentAmber;
        });

        try
        {
            var connected = await _adbService.PairWirelessAsync(_settings, ip, pairPort, password, ct);
            ConnectedTarget = connected;

            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                var targetLbl = isQr ? _lblQrStatus : _lblMdnsCodeStatus;
                targetLbl.Text = Loc.Tr($"جفت‌سازی و اتصال موفق به {connected}", $"Paired and connected to {connected}");
                targetLbl.ForeColor = AccentGreen;
                DialogResult = DialogResult.OK;
                Close();
            });
        }
        catch (Exception ex)
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                var targetLbl = isQr ? _lblQrStatus : _lblMdnsCodeStatus;
                targetLbl.Text = ex.Message;
                targetLbl.ForeColor = AccentRed;
                _btnPairWithCode.Enabled = true;
                _btnRegenerateQr.Enabled = true;
                if (!isQr)
                    MessageBox.Show(this, ex.Message, Loc.Tr("خطا در جفت‌سازی بی‌سیم", "Wireless Pairing Error"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            });
            if (isQr)
                await GenerateFreshQrAsync();
        }
        finally
        {
            _pairingInProgress = false;
        }
    }

    private static string RandomToken(int length)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        Span<byte> buf = stackalloc byte[length];
        RandomNumberGenerator.Fill(buf);
        var result = new char[length];
        for (var i = 0; i < length; i++)
            result[i] = chars[buf[i] % chars.Length];
        return new string(result);
    }
}
