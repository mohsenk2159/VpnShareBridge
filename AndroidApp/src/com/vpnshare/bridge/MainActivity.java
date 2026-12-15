package com.vpnshare.bridge;

import android.Manifest;
import android.app.Activity;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.ConnectivityManager;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.os.Build;
import android.os.Bundle;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.security.SecureRandom;

public final class MainActivity extends Activity {
    private static final int BG_DARK = Color.parseColor("#0F172A");
    private static final int CARD_BG = Color.parseColor("#1E293B");
    private static final int CARD_BORDER = Color.parseColor("#334155");
    private static final int TEXT_PRIMARY = Color.parseColor("#F8FAFC");
    private static final int TEXT_MUTED = Color.parseColor("#94A3B8");
    private static final int ACCENT_GREEN = Color.parseColor("#10B981");
    private static final int ACCENT_RED = Color.parseColor("#E11D48");
    private static final int ACCENT_AMBER = Color.parseColor("#F59E0B");
    private static final int ACCENT_SLATE = Color.parseColor("#475569");

    private LinearLayout rootLayout;
    private TextView subHeader;
    private Button btnLang;
    private TextView lblStatusTitle;
    private TextView lblStatusSub;
    private LinearLayout bannerLayout;
    private TextView keyShareState;
    private TextView valShareState;
    private TextView keyVpnState;
    private TextView valVpnState;
    private TextView keyLanAccessState;
    private TextView valLanAccessState;
    private TextView keyLanAddr;
    private TextView valLanAddr;
    private TextView keyPinCode;
    private TextView valPinCode;
    private Button btnToggle;
    private Button btnNewPin;
    private CheckBox chkRequirePin;
    private TextView noteText;

    private ConnectivityManager.NetworkCallback vpnCallback;

    private final BroadcastReceiver stateReceiver = new BroadcastReceiver() {
        @Override
        public void onReceive(Context context, Intent intent) {
            refreshUi();
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        ensureDefaultPin();
        buildUi();
        requestNotificationPermissionIfNeeded();
    }

    @Override
    protected void onResume() {
        super.onResume();
        IntentFilter filter = new IntentFilter(BridgeService.ACTION_STATE_CHANGED);
        if (Build.VERSION.SDK_INT >= 33) {
            registerReceiver(stateReceiver, filter, Context.RECEIVER_NOT_EXPORTED);
        } else {
            registerReceiver(stateReceiver, filter);
        }
        registerLiveVpnWatcher();
        refreshUi();
    }

    @Override
    protected void onPause() {
        try {
            unregisterReceiver(stateReceiver);
        } catch (Exception ignored) {
        }
        if (vpnCallback != null) {
            try {
                ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
                if (cm != null) cm.unregisterNetworkCallback(vpnCallback);
            } catch (Exception ignored) {
            }
            vpnCallback = null;
        }
        super.onPause();
    }

    private void ensureDefaultPin() {
        SharedPreferences prefs = getSharedPreferences(BridgeService.PREFS_NAME, MODE_PRIVATE);
        if (!prefs.contains(BridgeService.KEY_PIN)) {
            prefs.edit()
                .putString(BridgeService.KEY_PIN, generatePin())
                .putBoolean(BridgeService.KEY_REQUIRE_PIN, true)
                .apply();
        }
    }

    private void buildUi() {
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(BG_DARK);
        scroll.setFillViewport(true);

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(dp(20), dp(28), dp(20), dp(24));
        rootLayout = root;

        LinearLayout headerRow = new LinearLayout(this);
        headerRow.setOrientation(LinearLayout.HORIZONTAL);
        headerRow.setGravity(Gravity.CENTER_VERTICAL);

        TextView header = new TextView(this);
        header.setText("VpnShare Bridge Mobile");
        header.setTextColor(TEXT_PRIMARY);
        header.setTextSize(TypedValue.COMPLEX_UNIT_SP, 21);
        header.setTypeface(null, Typeface.BOLD);
        LinearLayout.LayoutParams hdrLp = new LinearLayout.LayoutParams(
            0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
        headerRow.addView(header, hdrLp);

        btnLang = new Button(this);
        btnLang.setAllCaps(false);
        btnLang.setTextColor(TEXT_PRIMARY);
        btnLang.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        btnLang.setTypeface(null, Typeface.BOLD);
        btnLang.setBackground(roundedRect(ACCENT_SLATE, 8, CARD_BORDER));
        btnLang.setPadding(dp(12), dp(6), dp(12), dp(6));
        btnLang.setMinHeight(0);
        btnLang.setMinimumHeight(0);
        btnLang.setOnClickListener(v -> toggleLanguage());
        headerRow.addView(btnLang);
        root.addView(headerRow);

        subHeader = new TextView(this);
        subHeader.setTextColor(TEXT_MUTED);
        subHeader.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        subHeader.setPadding(0, dp(4), 0, dp(18));
        root.addView(subHeader);

        // Status Card
        LinearLayout statusCard = createCard();
        bannerLayout = new LinearLayout(this);
        bannerLayout.setOrientation(LinearLayout.VERTICAL);
        bannerLayout.setPadding(dp(14), dp(12), dp(14), dp(12));
        bannerLayout.setBackground(roundedRect(Color.parseColor("#263144"), 10, 0));

        lblStatusTitle = new TextView(this);
        lblStatusTitle.setTextColor(TEXT_PRIMARY);
        lblStatusTitle.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        lblStatusTitle.setTypeface(null, Typeface.BOLD);
        bannerLayout.addView(lblStatusTitle);

        lblStatusSub = new TextView(this);
        lblStatusSub.setTextColor(TEXT_MUTED);
        lblStatusSub.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        lblStatusSub.setPadding(0, dp(4), 0, 0);
        bannerLayout.addView(lblStatusSub);

        LinearLayout.LayoutParams bannerLp = new LinearLayout.LayoutParams(
            LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        bannerLp.bottomMargin = dp(12);
        statusCard.addView(bannerLayout, bannerLp);

        TextView[] r1 = addRowPair(statusCard);
        keyShareState = r1[0]; valShareState = r1[1];
        TextView[] r2 = addRowPair(statusCard);
        keyVpnState = r2[0]; valVpnState = r2[1];
        TextView[] r3 = addRowPair(statusCard);
        keyLanAccessState = r3[0]; valLanAccessState = r3[1];
        TextView[] r4 = addRowPair(statusCard);
        keyLanAddr = r4[0]; valLanAddr = r4[1];
        TextView[] r5 = addRowPair(statusCard);
        keyPinCode = r5[0]; valPinCode = r5[1];

        LinearLayout.LayoutParams cardLp = new LinearLayout.LayoutParams(
            LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        cardLp.bottomMargin = dp(16);
        root.addView(statusCard, cardLp);

        // Primary Toggle Button
        btnToggle = new Button(this);
        btnToggle.setAllCaps(false);
        btnToggle.setTextColor(Color.WHITE);
        btnToggle.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        btnToggle.setTypeface(null, Typeface.BOLD);
        btnToggle.setPadding(dp(16), dp(14), dp(16), dp(14));
        btnToggle.setOnClickListener(v -> toggleService());
        LinearLayout.LayoutParams toggleLp = new LinearLayout.LayoutParams(
            LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        toggleLp.bottomMargin = dp(16);
        root.addView(btnToggle, toggleLp);

        // Security Card
        LinearLayout secCard = createCard();
        SharedPreferences prefs = getSharedPreferences(BridgeService.PREFS_NAME, MODE_PRIVATE);

        chkRequirePin = new CheckBox(this);
        chkRequirePin.setTextColor(TEXT_PRIMARY);
        chkRequirePin.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        chkRequirePin.setChecked(prefs.getBoolean(BridgeService.KEY_REQUIRE_PIN, true));
        chkRequirePin.setOnCheckedChangeListener((buttonView, isChecked) -> {
            prefs.edit().putBoolean(BridgeService.KEY_REQUIRE_PIN, isChecked).apply();
            restartIfRunning();
            refreshUi();
        });
        secCard.addView(chkRequirePin);

        btnNewPin = new Button(this);
        btnNewPin.setAllCaps(false);
        btnNewPin.setTextColor(TEXT_PRIMARY);
        btnNewPin.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        btnNewPin.setBackground(roundedRect(ACCENT_SLATE, 8, 0));
        btnNewPin.setOnClickListener(v -> {
            prefs.edit().putString(BridgeService.KEY_PIN, generatePin()).apply();
            restartIfRunning();
            refreshUi();
        });
        LinearLayout.LayoutParams pinBtnLp = new LinearLayout.LayoutParams(
            LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        pinBtnLp.topMargin = dp(10);
        secCard.addView(btnNewPin, pinBtnLp);

        root.addView(secCard, cardLp);

        noteText = new TextView(this);
        noteText.setTextColor(TEXT_MUTED);
        noteText.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        noteText.setLineSpacing(dp(3), 1f);
        root.addView(noteText);

        scroll.addView(root);
        setContentView(scroll);
    }

    private void toggleService() {
        Intent i = new Intent(this, BridgeService.class);
        if (BridgeService.isRunning) {
            i.setAction(BridgeService.ACTION_STOP);
            startService(i);
        } else {
            i.setAction(BridgeService.ACTION_START);
            if (Build.VERSION.SDK_INT >= 26) {
                startForegroundService(i);
            } else {
                startService(i);
            }
        }
        btnToggle.postDelayed(this::refreshUi, 350);
    }

    private void restartIfRunning() {
        if (!BridgeService.isRunning) {
            return;
        }
        Intent stop = new Intent(this, BridgeService.class);
        stop.setAction(BridgeService.ACTION_STOP);
        startService(stop);
        btnToggle.postDelayed(() -> {
            Intent start = new Intent(this, BridgeService.class);
            start.setAction(BridgeService.ACTION_START);
            if (Build.VERSION.SDK_INT >= 26) {
                startForegroundService(start);
            } else {
                startService(start);
            }
        }, 300);
    }

    private void toggleLanguage() {
        SharedPreferences prefs = getSharedPreferences(BridgeService.PREFS_NAME, MODE_PRIVATE);
        String next = BridgeService.isEnglish(this) ? "fa" : "en";
        prefs.edit().putString(BridgeService.KEY_LANG, next).apply();
        if (BridgeService.isRunning) {
            Intent refresh = new Intent(this, BridgeService.class);
            refresh.setAction(BridgeService.ACTION_REFRESH_LANG);
            startService(refresh);
        }
        refreshUi();
    }

    private void refreshUi() {
        boolean running = BridgeService.isRunning;
        boolean vpnOn = BridgeService.checkVpnActive(this);
        boolean lanBlocked = vpnOn && BridgeService.isLanBlockedByActiveVpn(this);
        String ip = BridgeService.getLanIpv4Address();
        SharedPreferences prefs = getSharedPreferences(BridgeService.PREFS_NAME, MODE_PRIVATE);
        boolean en = BridgeService.isEnglish(this);
        boolean requirePin = prefs.getBoolean(BridgeService.KEY_REQUIRE_PIN, true);
        String pin = prefs.getString(BridgeService.KEY_PIN, "123456");

        rootLayout.setLayoutDirection(en ? View.LAYOUT_DIRECTION_LTR : View.LAYOUT_DIRECTION_RTL);
        btnLang.setText(en ? "فارسی" : "EN");
        subHeader.setText(en
            ? "Optional companion app for easy Wi-Fi VPN sharing without USB or ADB"
            : "اپ همراه اختیاری برای اتصال آسان لپ‌تاپ بدون کابل و بدون ADB");
        keyShareState.setText(en ? "Share Status:" : "وضعیت اشتراک:");
        keyVpnState.setText(en ? "Phone VPN:" : "VPN گوشی:");
        keyLanAccessState.setText(en ? "LAN Wi-Fi Path:" : "مسیر وای‌فای (LAN):");
        keyLanAddr.setText(en ? "Wi-Fi Address:" : "آدرس وای‌فای:");
        keyPinCode.setText(en ? "Access PIN:" : "کد اتصال (PIN):");
        chkRequirePin.setText(en ? "Protect with 6-digit PIN over Wi-Fi" : "محافظت با کد اتصال (PIN) روی وای‌فای");
        btnNewPin.setText(en ? "Generate New PIN" : "ساخت کد اتصال جدید");
        noteText.setText(en
            ? "Guide: Connect any VPN (MahsaNG, v2rayNG, Hiddify, Iran IP Connect, Tailscale, etc.) first, then tap Start above. Enable \"Bypass LAN\" in your VPN app settings so Android allows incoming Wi-Fi proxy connections without ADB."
            : "راهنما: ابتدا هر VPN دلخواه (Iran IP Connect، MahsaNG، Tailscale و...) را در گوشی وصل کنید، سپس دکمه بالا را بزنید. برنامه VpnShareBridge.exe روی لپ‌تاپ خودکار این گوشی را در وای‌فای پیدا می‌کند (در صورت مسدود بودن LAN، گزینه Bypass LAN را در تنظیمات VPN روشن کنید).");

        if (running && vpnOn && lanBlocked) {
            bannerLayout.setBackground(roundedRect(Color.parseColor("#4A2C12"), 10, 0));
            lblStatusTitle.setText(en
                ? "Warning: Active VPN blocks local Wi-Fi (LAN)"
                : "هشدار: VPN فعلی مسیر شبکه محلی (LAN) را بسته است");
            lblStatusSub.setText(en
                ? "Android blocks incoming Wi-Fi app ports when Bypass LAN is OFF. Enable \"Bypass LAN\" in your VPN app settings and reconnect VPN, or use Auto (USB / Wireless Debugging) mode on PC."
                : "اندروید وقتی Bypass LAN خاموش باشد، اتصال وای‌فای به اپ‌های گوشی را مسدود می‌کند. در تنظیمات برنامه VPN گزینه «Bypass LAN» را روشن و VPN را قطع و وصل کنید؛ یا روی لپ‌تاپ حالت «خودکار» (USB / Wireless Debugging) را بزنید.");
        } else if (running && vpnOn) {
            bannerLayout.setBackground(roundedRect(Color.parseColor("#10443B"), 10, 0));
            lblStatusTitle.setText(en
                ? "Active — Ready for Windows Connection"
                : "فعال — آماده اتصال لپ‌تاپ به VPN");
            lblStatusSub.setText(en
                ? "VpnShareBridge.exe on your PC will auto-discover this phone on Wi-Fi."
                : "برنامه لپ‌تاپ در همین وای‌فای به‌صورت خودکار گوشی را پیدا می‌کند.");
        } else if (running) {
            bannerLayout.setBackground(roundedRect(Color.parseColor("#423418"), 10, 0));
            lblStatusTitle.setText(en
                ? "Running — Waiting for Phone VPN"
                : "روشن — در انتظار VPN گوشی");
            lblStatusSub.setText(en
                ? "Turn ON your VPN app on the phone to begin sharing."
                : "لطفاً VPN خود را در گوشی روشن کنید تا اشتراک شروع شود.");
        } else {
            bannerLayout.setBackground(roundedRect(Color.parseColor("#263144"), 10, 0));
            lblStatusTitle.setText(en ? "Off" : "خاموش");
            lblStatusSub.setText(en
                ? "Tap below to start sharing your phone's VPN with Windows."
                : "برای اشتراک‌گذاری VPN گوشی با لپ‌تاپ دکمه زیر را بزنید.");
        }

        valShareState.setText(running
            ? (en ? "Active (Port " + BridgeService.SOCKS_PORT + ")" : "فعال (پورت " + BridgeService.SOCKS_PORT + ")")
            : (en ? "Off" : "خاموش"));
        valShareState.setTextColor(running ? ACCENT_GREEN : TEXT_MUTED);

        valVpnState.setText(vpnOn
            ? (en ? "Active & Connected" : "فعال و متصل")
            : (en ? "Off" : "خاموش"));
        valVpnState.setTextColor(vpnOn ? ACCENT_GREEN : ACCENT_AMBER);

        if (lanBlocked) {
            valLanAccessState.setText(en
                ? "Blocked by VPN (Bypass LAN OFF)"
                : "مسدود توسط VPN (Bypass LAN خاموش)");
            valLanAccessState.setTextColor(ACCENT_AMBER);
        } else {
            valLanAccessState.setText(vpnOn
                ? (en ? "Open & Ready" : "باز و آماده اتصال")
                : (en ? "Ready" : "آماده"));
            valLanAccessState.setTextColor(vpnOn ? ACCENT_GREEN : TEXT_MUTED);
        }

        valLanAddr.setText(ip + ":" + BridgeService.SOCKS_PORT);
        valLanAddr.setTextColor(TEXT_PRIMARY);

        valPinCode.setText(requirePin ? pin : (en ? "Disabled (Open on Wi-Fi)" : "غیرفعال (آزاد روی وای‌فای)"));
        valPinCode.setTextColor(requirePin ? ACCENT_GREEN : ACCENT_AMBER);

        btnToggle.setText(running
            ? (en ? "Stop VPN Sharing" : "خاموش کردن اشتراک VPN")
            : (en ? "Start VPN Sharing" : "روشن کردن اشتراک VPN"));
        btnToggle.setBackground(roundedRect(running ? ACCENT_RED : ACCENT_GREEN, 12, 0));
    }

    private void registerLiveVpnWatcher() {
        try {
            ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm == null) return;
            NetworkRequest req = new NetworkRequest.Builder()
                .addTransportType(NetworkCapabilities.TRANSPORT_VPN)
                .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                .build();
            vpnCallback = new ConnectivityManager.NetworkCallback() {
                @Override public void onAvailable(Network network) { runOnUiThread(() -> refreshUi()); }
                @Override public void onLost(Network network) { runOnUiThread(() -> refreshUi()); }
                @Override public void onLinkPropertiesChanged(Network network, LinkProperties linkProperties) { runOnUiThread(() -> refreshUi()); }
            };
            cm.registerNetworkCallback(req, vpnCallback);
        } catch (Exception ignored) {
        }
    }

    private void requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= 33) {
            if (checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 100);
            }
        }
    }

    private LinearLayout createCard() {
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(dp(14), dp(14), dp(14), dp(14));
        card.setBackground(roundedRect(CARD_BG, 12, CARD_BORDER));
        return card;
    }

    private TextView[] addRowPair(LinearLayout card) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setPadding(0, dp(4), 0, dp(4));

        TextView key = new TextView(this);
        key.setTextColor(TEXT_MUTED);
        key.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        key.setGravity(Gravity.START);
        row.addView(key);

        TextView val = new TextView(this);
        val.setTextColor(TEXT_PRIMARY);
        val.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        val.setTypeface(null, Typeface.BOLD);
        val.setGravity(Gravity.END);
        LinearLayout.LayoutParams valLp = new LinearLayout.LayoutParams(
            0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
        row.addView(val, valLp);

        card.addView(row);
        return new TextView[]{key, val};
    }

    private GradientDrawable roundedRect(int fillColor, int radiusDp, int strokeColor) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(fillColor);
        d.setCornerRadius(dp(radiusDp));
        if (strokeColor != 0) {
            d.setStroke(dp(1), strokeColor);
        }
        return d;
    }

    private int dp(int v) {
        return (int) TypedValue.applyDimension(
            TypedValue.COMPLEX_UNIT_DIP, v, getResources().getDisplayMetrics());
    }

    private static String generatePin() {
        SecureRandom rng = new SecureRandom();
        int code = 100000 + rng.nextInt(900000);
        return Integer.toString(code);
    }
}
