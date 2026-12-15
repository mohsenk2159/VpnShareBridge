<div align="center">

<img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20Android%207%2B-10B981?style=for-the-badge&logo=windows&logoColor=white" alt="Platform" />
<img src="https://img.shields.io/badge/.NET-10.0%20WinForms-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" />
<img src="https://img.shields.io/badge/Android-SDK%2024--35%20%7C%20No%20Root-3DDC84?style=for-the-badge&logo=android&logoColor=black" alt="Android" />
<img src="https://img.shields.io/badge/License-MIT-0F172A?style=for-the-badge" alt="MIT License" />

# 🛡️ VpnShare Bridge

### 🌐 Share Any Active Mobile VPN with Your Windows PC — Zero Root, Zero Admin Rights, Clean Auto-Restore

**پل هوشمند اشتراک‌گذاری هر VPN فعال گوشی با لپ‌تاپ ویندوز — بدون روت، بدون نیاز به دسترسی ادمین و با بازگشت خودکار تنظیمات اینترنت**

[🇺🇸 English Documentation](#-english-guide) • [🇮🇷 راهنمای کامل فارسی](#-راهنمای-کامل-فارسی) • [📦 Releases](https://github.com/mohsenk2159/VpnShareBridge/releases)

</div>

---

## ✨ Highlights | ویژگی‌های کلیدی

| Feature | 🇺🇸 English | 🇮🇷 فارسی |
| :--- | :--- | :--- |
| 🧠 **Smart VPN Auto-Monitor** | Automatically detects any active VPN (`MahsaNG`, `v2rayNG`, `Hiddify`, `Iran IP Connect`, `Tailscale`, `WireGuard`, etc.) and connects/disconnects Windows proxy automatically | تشخیص خودکار هر نوع VPN فعال روی گوشی و اتصال/قطع خودکار پراکسی ویندوز هم‌زمان با VPN گوشی |
| 🔒 **Zero-Root & Zero-Admin** | Works on completely unrooted Android phones and standard Windows accounts (no TUN driver or UAC elevation required) | بدون نیاز به روت گوشی و بدون نیاز به دسترسی Administrator در ویندوز |
| 📡 **3 Flexible Connection Paths** | **1)** Wireless ADB pairing via **QR Code / 6-digit code** (no USB cable), **2)** USB / Wi-Fi ADB (`tcpip 5555`), **3)** Optional **Android Companion App** | **۳ روش اتصال:** جفت‌سازی بی‌سیم با **QR Code / کد ۶ رقمی** بدون کابل، اتصال با کابل **USB / Wi-Fi** و **اپ همراه اختیاری اندروید** |
| 🔄 **Embedded Relay Fallback** | Built-in `dalvikvm` SOCKS5 relay (`vpnshare_socks.jar`) automatically handles VPN apps without native SOCKS ports (e.g. Tailscale) | رله داخلی خودکار برای VPNهایی که پورت SOCKS5 محلی ندارند (مانند Tailscale و WireGuard) |
| 🧹 **Bulletproof Cleanup** | Saves previous proxy settings and restores normal internet on Stop, Exit, Windows Sign-out, crash recovery, or `--restore` | ذخیره تنظیمات قبلی و بازگردانی ۱۰۰٪ عادی اینترنت هنگام خاموش کردن، خروج، خاموشی ویندوز یا دستور `--restore` |
| 🌐 **Zero DNS Leaks** | Sends hostnames directly through SOCKS5 (`ATYP = 0x03`) so DNS resolves inside your phone's VPN tunnel | ارسال مستقیم نام دامنه (`ATYP = 0x03`) برای جلوگیری از نشت DNS و عبور کامل ترافیک مرورگر از تونل گوشی |
| 🗣️ **Bilingual UI (`EN` / `فارسی`)** | Built-in live English (LTR) & Persian (RTL) switcher in both Windows and Android apps | دکمه تغییر آنی زبان انگلیسی (چپ‌چین) و فارسی (راست‌چین) در هر دو برنامه ویندوز و اندروید |

---

## 🏗️ Architecture | معماری سیستم

```mermaid
flowchart LR
    W["💻 Windows Apps & Browsers<br/>System Proxy 127.0.0.1:10809"] -->|HTTP / CONNECT| P["⚙️ VpnShareBridge.exe<br/>Local HTTP→SOCKS5 + Smart Monitor"]
    P -->|Method A: USB / Wi-Fi ADB<br/>adb forward tcp:10808| A["🤖 Phone Local SOCKS5 or<br/>Embedded dalvikvm Relay :10899"]
    P -->|Method B: Optional Companion<br/>Wi-Fi LAN :10880 + PIN Auth| C["📱 VpnShare Bridge Mobile<br/>Socks5Server + Status :10881"]
    A --> V["🛡️ Active Android VPN (tun0)<br/>MahsaNG / v2rayNG / Tailscale / ..."]
    C --> V
    V --> I(("🌍 Internet"))
```

---

<a id="-english-guide"></a>
# 🇺🇸 English Guide (0 to 100)

## 📋 Prerequisites

1. **Windows 10 / 11 (x64)**
2. **Android Phone (Android 7.0+)** with your favorite VPN app installed (`MahsaNG`, `v2rayNG`, `Hiddify`, `Iran IP Connect`, `Tailscale`, `WireGuard`, etc.)
3. **Android Platform Tools (`adb.exe`)** *(required only for ADB USB/Wireless modes — not needed in Companion-only mode)*:
   - Automatically detected if installed via Android Studio (`%LocalAppData%\Android\Sdk\platform-tools\adb.exe`), in system `PATH`, or placed right next to `VpnShareBridge.exe` (inside `platform-tools\adb.exe` or `adb.exe`).
   - Official download: [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools)

---

## 📥 Step 1 — Download & Install

### Option A: Prebuilt Release (Fastest ⚡)
1. Go to [**Releases**](https://github.com/mohsenk2159/VpnShareBridge/releases/latest).
2. Download **`VpnShareBridge.exe`** and **`VpnShareBridgeMobile.apk`** *(optional mobile companion)* and keep them in the same folder (for example `D:\Tools\VpnShareBridge\`).
3. If you don't already have Android Studio installed, extract Google's **`platform-tools`** folder next to `VpnShareBridge.exe`.
4. Double-click **`VpnShareBridge.exe`** and click **`EN`** in the top corner to switch the interface to English (`EN` / `فارسی` works anytime on both Windows and Android). *(Tip: click **`Shortcut`** to add a Desktop shortcut.)*

### Option B: Build from Source 🛠️
Requires **.NET 10 SDK**, **JDK 17+**, and **Android SDK Build-Tools 36 (`android-35`)** if rebuilding the APK:

```powershell
# 1. Clone repository
git clone https://github.com/mohsenk2159/VpnShareBridge.git
cd VpnShareBridge

# 2. (Optional) Build & sign the Android Companion APK
powershell -ExecutionPolicy Bypass -File .\AndroidApp\build_apk.ps1

# 3. Publish standalone single-file Windows executable
dotnet publish .\VpnShareBridge.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\App
```

---

## 🚀 Step 2 — Choose Your Setup Method

### 🥇 Method 1: Wireless Debugging (Zero Cable — Recommended for Android 11+)
Use this once to pair your phone wirelessly with **no USB cable**:

1. Connect your PC and Android phone to the **same Wi-Fi network**.
2. On your phone: **Settings → About phone → Software information → tap `Build number` 7 times** to unlock Developer Options.
3. Open **Settings → Developer options → enable `Wireless debugging`**.
4. In `VpnShareBridge.exe`, click **`Wireless Pair (QR / 6-Digit PIN)`**:
   - **Scan QR Code (Fast) tab:** On phone tap **Wireless debugging → Pair device with QR code** and scan the QR code shown on Windows.
   - **6-Digit Pairing Code tab:** On phone tap **Wireless debugging → Pair device with pairing code**; `VpnShareBridge` auto-discovers the phone via mDNS—just enter the **6-digit code** and click **`Pair & Connect Wirelessly`**.
5. Make sure **Mode** is set to **`Auto (USB / Wi-Fi ADB / Mobile App)`** and click the green **`Start Smart VPN Monitor`** button.
6. Turn ON any VPN on your phone — within ~2–3 seconds your Windows proxy turns ON automatically!

> 💡 **Important:** Android's Wireless Debugging **pairing** step (`QR / 6-digit code`) relies on Android's system dialog, so enabling Wireless Debugging on the phone once is mandatory by Android OS security design.

---

### 🥈 Method 2: USB Cable (Plug & Play — Works on Android 7+)
Great when your phone lacks Wireless Debugging QR pairing (Android 7–10) or you want instant setup:

1. On your phone: **Developer options → enable `USB debugging`**.
2. Connect the USB cable and tap **Allow** on the phone's RSA fingerprint prompt.
3. Click **`Start Smart VPN Monitor`** in **`Auto`** mode — `VpnShareBridge` connects over USB and even auto-prepares Wi-Fi `tcpip 5555` (or click **`Wi-Fi via USB`** once and unplug the cable!).

---

### 🥉 Method 3: Android Companion App (`VpnShareBridgeMobile.apk` — Optional, No ADB)
Designed for non-technical users or phones without Developer Options enabled:

1. Install **`VpnShareBridgeMobile.apk`** onto the phone (manually or via the **`Install APK`** button in `VpnShareBridge.exe` when connected via ADB).
2. Open **VpnShare Bridge** on the phone (tap **`EN`** at the top if needed), note the **6-digit PIN**, and tap **`Start VPN Sharing`**.
3. On Windows, keep **`Auto (USB / Wi-Fi ADB / Mobile App)`** or choose **`Mobile App Only (No ADB)`**, enter the **PIN** in the **`PIN:`** field, and click **`Start Smart VPN Monitor`**.
4. ⚠️ **Crucial Android Networking Rule (`Bypass LAN`):**
   - If your phone's VPN routes `0.0.0.0/0` into `tun0` **without** LAN bypass (for example, `MahsaNG` default settings), Android's kernel/eBPF stack blocks incoming Wi-Fi LAN connections to regular app ports (`10880`/`10881`).
   - **Fix:** Inside your VPN app settings (e.g., `MahsaNG` / `v2rayNG` / `Hiddify`), enable **`Bypass LAN`** and reconnect the VPN! `VpnShare Bridge` on Android automatically checks active VPN routes and warns you in amber if `Bypass LAN` is missing.
   - *(Note: ADB Modes 1 & 2 work even WITHOUT `Bypass LAN`, because Android exempts `adbd`.)*

---

## 🔧 Ports, CLI & Troubleshooting

| Component | Port / Path | Purpose |
| :--- | :--- | :--- |
| Windows Local HTTP Proxy | `127.0.0.1:10809` | Applied to Windows `HKCU\...\Internet Settings` |
| Local ADB Forward / Relay | `127.0.0.1:10808` | Local SOCKS5 tunnel target |
| Phone Fallback Relay (`MobileSocks`) | `127.0.0.1:10899` | Embedded `dalvikvm` SOCKS5 server on phone |
| Companion SOCKS5 Server | `*:10880` | RFC 1929 PIN-protected SOCKS5 in `BridgeService` |
| Companion HTTP Status / UDP Discover | `*:10881` / `*:45880` | Auto-discovery (`_vpnshare._tcp.` mDNS + HTTP `/status` + UDP) |
| Settings & Proxy Backup | `%LocalAppData%\VpnShareBridge\` | Stores `settings.json` and `proxy_backup.json` |

- **Emergency Proxy Recovery CLI:**
  ```powershell
  .\VpnShareBridge.exe --restore
  ```
  Immediately restores original Windows proxy settings and removes ADB forwards without opening the GUI.

---

<a id="-راهنمای-کامل-فارسی"></a>
# 🇮🇷 راهنمای کامل نصب و راه‌اندازی (از ۰ تا ۱۰۰)

## 📋 پیش‌نیازها

1. **ویندوز ۱۰ یا ۱۱ (۶۴ بیتی)**
2. **گوشی اندروید (نسخه ۷ به بالا)** با هر برنامه VPN دلخواه (`MahsaNG`، `v2rayNG`، `Hiddify`، `Iran IP Connect`، `Tailscale`، `WireGuard` و...)
3. **ابزار `adb.exe`** *(فقط برای روش‌های اتصال با USB و Wireless Debugging لازم است؛ برای روش اپ همراه نیازی به ADB نیست)*:
   - اگر Android Studio دارید، برنامه به‌صورت خودکار مسیر `%LocalAppData%\Android\Sdk\platform-tools\adb.exe` را پیدا می‌کند.
   - اگر Android Studio ندارید، کافی است پوشه [`platform-tools`](https://developer.android.com/tools/releases/platform-tools) گوگل را دانلود و کنار فایل `VpnShareBridge.exe` کپی کنید (یا به `PATH` ویندوز اضافه کنید).

---

## 📥 مرحله ۱ — دانلود و آماده‌سازی

### روش اول: دانلود نسخه آماده (سریع‌ترین راه ⚡)
1. وارد بخش [**Releases**](https://github.com/mohsenk2159/VpnShareBridge/releases/latest) شوید.
2. فایل **`VpnShareBridge.exe`** (و در صورت نیاز **`VpnShareBridgeMobile.apk`**) را دانلود کرده و کنار هم در یک پوشه قرار دهید (مثلاً `D:\VpnShareBridge`).
3. در صورت نداشتن Android Studio، پوشه **`platform-tools`** را در کنار `VpnShareBridge.exe` قرار دهید.
4. فایل **`VpnShareBridge.exe`** را اجرا کنید *(با دکمه **`EN` / `فارسی`** در بالا می‌توانید زبان برنامه را هر لحظه بین فارسی و انگلیسی تغییر دهید و با **`میانبر دسکتاپ`** شورت‌کات بسازید)*.

### روش دوم: کامپایل از سورس 🛠️
```powershell
git clone https://github.com/mohsenk2159/VpnShareBridge.git
cd VpnShareBridge

# ساخت و امضای اختیاری APK اندروید (نیازمند JDK 17 و Android SDK 35 / Build-Tools 36)
powershell -ExecutionPolicy Bypass -File .\AndroidApp\build_apk.ps1

# ساخت فایل اجرایی یکپارچه ویندوز (نیازمند .NET 10 SDK)
dotnet publish .\VpnShareBridge.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\App
```

---

## 🚀 مرحله ۲ — راه‌اندازی و اتصال (۳ روش کاربردی)

### 🥇 روش ۱: اتصال بی‌سیم بدون کابل (QR Code یا کد ۶ رقمی — اندروید ۱۱ و بالاتر)
این روش فقط **یک‌بار** برای جفت‌سازی (Pair) انجام می‌شود و دیگر نیازی به کابل ندارید:

1. گوشی و لپ‌تاپ را به **یک وای‌فای مشترک** وصل کنید.
2. در گوشی به **Settings ← About phone ← Software information** بروید و **۷ بار روی `Build number`** بزنید تا منوی **Developer options** باز شود.
3. وارد **Developer options** شوید و گزینه **`Wireless debugging`** را روشن کنید.
4. در برنامه `VpnShareBridge.exe` روی دکمه آبی **`اتصال بی‌سیم (QR / کد ۶ رقمی)`** کلیک کنید:
   - **روش QR Code:** در گوشی روی *Wireless debugging ← Pair device with QR code* بزنید و کد روی صفحه ویندوز را اسکن کنید.
   - **روش کد ۶ رقمی:** در گوشی روی *Wireless debugging ← Pair device with pairing code* بزنید؛ برنامه گوشی را خودکار با mDNS پیدا می‌کند — فقط **کد ۶ رقمی** را وارد و روی جفت‌سازی کلیک کنید.
5. مطمئن شوید حالت اتصال روی **`خودکار (USB / Wi-Fi ADB / اپ موبایل)`** است و دکمه سبز **`روشن کردن موتور هوشمند VPN`** را بزنید.
6. حالا هر VPN دلخواهی را روی گوشی روشن کنید؛ موتور هوشمند ظرف ۲ تا ۳ ثانیه به‌صورت خودکار پراکسی ویندوز را فعال و کل مرورگرهای سیستم را پشت VPN گوشی می‌برد!

---

### 🥈 روش ۲: اتصال با کابل USB (مناسب همه گوشی‌های اندروید ۷ به بالا)
اگر گوشی شما قابلیت Wireless Debugging ندارد یا می‌خواهید سریع با کابل وصل شوید:

1. در گوشی وارد **Developer options** شوید و **`USB debugging`** را روشن کنید.
2. کابل USB را به لپ‌تاپ وصل کرده و روی پیام **Allow USB debugging** در گوشی تائید (Allow) را بزنید.
3. در برنامه ویندوز دکمه **`روشن کردن موتور هوشمند VPN`** را بزنید.
4. اگر می‌خواهید بعد از اتصال اولیه کابل را جدا کنید و بی‌سیم ادامه دهید، کافی است یک‌بار روی دکمه **`Wi-Fi با USB`** کلیک کنید و سپس کابل را جدا کنید.

---

### 🥉 روش ۳: اپ همراه اندروید (`VpnShareBridgeMobile.apk` — بدون نیاز به ADB)
گزینه‌ای ساده و اختیاری برای زمانی که نخواهید وارد تنظیمات Developer Options گوشی شوید:

1. فایل **`VpnShareBridgeMobile.apk`** را روی گوشی نصب کنید (دستی یا با زدن دکمه **`نصب اپ گوشی`** وقتی گوشی از طریق ADB وصل است).
2. برنامه **VpnShare Bridge** را روی گوشی باز کنید، **کد ۶ رقمی (PIN)** نمایش‌داده‌شده را یادداشت کنید و دکمه **`روشن کردن اشتراک VPN`** را بزنید.
3. در برنامه ویندوز کد **PIN** را در کادر **`PIN:`** وارد کنید و حالت اتصال را روی **`خودکار (USB / Wi-Fi ADB / اپ موبایل)`** یا **`فقط اپ همراه موبایل (بدون ADB)`** بگذارید.
4. ⚠️ **نکته بسیار مهم درباره `Bypass LAN` در اندروید:**
   - بسیاری از برنامه‌های VPN (مثل **MahsaNG** در حالت پیش‌فرض) کل مسیر شبکه (`0.0.0.0/0`) را بدون استثنای شبکه محلی وارد تونل می‌کنند؛ در این حالت **خود سیستم‌عامل اندروید اجازه رسیدن بسته‌های وای‌فای به پورت اپ همراه (`10880`/`10881`) را نمی‌دهد.**
   - **راه‌حل:** در تنظیمات برنامه VPN گوشی (مثل MahsaNG / v2rayNG / Hiddify) گزینه **`Bypass LAN` (دور زدن شبکه محلی / LAN)** را روشن کنید و یک‌بار VPN را قطع و وصل کنید.
   - اپ همراه موبایل نیز به‌صورت خودکار این وضعیت را بررسی می‌کند و اگر `Bypass LAN` خاموش باشد، با بنر زرد رنگ به شما هشدار می‌دهد.
   - *(در روش‌های ۱ و ۲ با ADB، چون سرویس `adbd` سیستم از این محدودیت معاف است، حتی بدون روشن کردن `Bypass LAN` هم همه‌چیز کار می‌کند.)*

---

## 🛠️ دکمه‌ها و امکانات کاربردی برنامه

- **`تست IP`:** بررسی IP خروجی فعلی سیستم همراه با کشور/شهر از طریق `checkip.amazonaws.com` و `ipinfo.io`.
- **`ارسال به Tray` / تیک سینی سیستم:** اجرا در پس‌زمینه کنار ساعت ویندوز؛ با بستن پنجره می‌توانید تنظیم کنید برنامه در Tray فعال بماند.
- **`بازگردانی عادی`:** پاک‌سازی فوری پراکسی ویندوز و بازگشت شبکه به حالت کاملاً نرمال.
- **حالت خط فرمان اضطراری (`--restore`):**
  ```powershell
  .\VpnShareBridge.exe --restore
  ```
  اگر زمانی قبل از بستن برنامه سیستم خاموش شد، با اجرای مجدد یا اجرای دستور بالا تنظیمات ویندوز بلافاصله به حالت عادی برمی‌گردد.

---

## 🛡️ Security & Privacy | امنیت و حریم خصوصی

- 🔐 **Local-Only Windows Proxy:** Listens strictly on `127.0.0.1:10809` — never exposed to your LAN.
  - پراکسی محلی ویندوز فقط روی `127.0.0.1:10809` اجرا می‌شود و در شبکه محلی قابل دسترسی نیست.
- 🔑 **PIN-Protected Companion SOCKS5:** Mobile Companion enforces RFC 1929 username/PIN verification when enabled.
  - اپ همراه موبایل در صورت فعال بودن، اتصال SOCKS5 را با کد ۶ رقمی (PIN) محافظت می‌کند.
- 🧩 **Clean Registry Footprint:** Modifies only current-user WinINet keys (`HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings`) and restores exact pre-existing settings from backup.
  - فقط کلیدهای پراکسی کاربر فعلی در ویندوز تغییر داده می‌شوند و پس از قطع اتصال دقیقاً به حالت قبلی بازمی‌گردند.

---

<div align="center">

Built with ❤️ for seamless, zero-root mobile VPN sharing • Licensed under [MIT](LICENSE)

</div>
