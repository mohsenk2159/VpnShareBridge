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

    private TextView lblStatusTitle;
    private TextView lblStatusSub;
    private LinearLayout bannerLayout;
    private TextView valShareState;
    private TextView valVpnState;
    private TextView valLanAccessState;
    private TextView valLanAddr;
    private TextView valPinCode;
    private Button btnToggle;
    private Button btnNewPin;
    private CheckBox chkRequirePin;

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

        TextView header = new TextView(this);
        header.setText("VpnShare Bridge Mobile");
        header.setTextColor(TEXT_PRIMARY);
        header.setTextSize(TypedValue.COMPLEX_UNIT_SP, 22);
        header.setTypeface(null, Typeface.BOLD);
        header.setGravity(Gravity.END);
        root.addView(header);

        TextView subHeader = new TextView(this);
        subHeader.setText("اپ همراه اختیاری برای اتصال آسان لپ‌تاپ بدون کابل و بدون ADB");
        subHeader.setTextColor(TEXT_MUTED);
        subHeader.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        subHeader.setGravity(Gravity.END);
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
        lblStatusTitle.setGravity(Gravity.END);
        bannerLayout.addView(lblStatusTitle);

        lblStatusSub = new TextView(this);
        lblStatusSub.setTextColor(TEXT_MUTED);
        lblStatusSub.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        lblStatusSub.setGravity(Gravity.END);
        lblStatusSub.setPadding(0, dp(4), 0, 0);
        bannerLayout.addView(lblStatusSub);

        LinearLayout.LayoutParams bannerLp = new LinearLayout.LayoutParams(
            LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        bannerLp.bottomMargin = dp(12);
        statusCard.addView(bannerLayout, bannerLp);

        valShareState = addRow(statusCard, "وضعیت اشتراک:");
        valVpnState = addRow(statusCard, "VPN گوشی:");
        valLanAccessState = addRow(statusCard, "مسیر وای‌فای (LAN):");
        valLanAddr = addRow(statusCard, "آدرس وای‌فای:");
        valPinCode = addRow(statusCard, "کد اتصال (PIN):");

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
        chkRequirePin.setText("محافظت با کد اتصال (PIN) روی وای‌فای");
        chkRequirePin.setTextColor(TEXT_PRIMARY);
        chkRequirePin.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        chkRequirePin.setChecked(prefs.getBoolean(BridgeService.KEY_REQUIRE_PIN, true));
        chkRequirePin.setLayoutDirection(View.LAYOUT_DIRECTION_RTL);
        chkRequirePin.setOnCheckedChangeListener((buttonView, isChecked) -> {
            prefs.edit().putBoolean(BridgeService.KEY_REQUIRE_PIN, isChecked).apply();
            restartIfRunning();
            refreshUi();
        });
        secCard.addView(chkRequirePin);

        btnNewPin = new Button(this);
        btnNewPin.setAllCaps(false);
        btnNewPin.setText("ساخت کد اتصال جدید");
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

        TextView note = new TextView(this);
        note.setText("راهنما: ابتدا هر VPN دلخواه (Iran IP Connect، MahsaNG، Tailscale و...) را در گوشی وصل کنید، سپس دکمه بالا را بزنید. برنامه VpnShareBridge.exe روی لپ‌تاپ خودکار این گوشی را در وای‌فای پیدا می‌کند (بدون نیاز به کابل یا Developer Options).");
        note.setTextColor(TEXT_MUTED);
        note.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        note.setGravity(Gravity.END);
        note.setLineSpacing(dp(3), 1f);
        root.addView(note);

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

    private void refreshUi() {
        boolean running = BridgeService.isRunning;
        boolean vpnOn = BridgeService.checkVpnActive(this);
        boolean lanBlocked = vpnOn && BridgeService.isLanBlockedByActiveVpn(this);
        String ip = BridgeService.getLanIpv4Address();
        SharedPreferences prefs = getSharedPreferences(BridgeService.PREFS_NAME, MODE_PRIVATE);
        boolean requirePin = prefs.getBoolean(BridgeService.KEY_REQUIRE_PIN, true);
        String pin = prefs.getString(BridgeService.KEY_PIN, "123456");

        if (running && vpnOn && lanBlocked) {
            bannerLayout.setBackground(roundedRect(Color.parseColor("#4A2C12"), 10, 0));
            lblStatusTitle.setText("هشدار: VPN فعلی مسیر شبکه محلی (LAN) را بسته است");
            lblStatusSub.setText("اندروید وقتی Bypass LAN خاموش باشد، اتصال وای‌فای به اپ‌های گوشی را مسدود می‌کند. در تنظیمات برنامه VPN گزینه «Bypass LAN» را روشن و VPN را قطع و وصل کنید؛ یا روی لپ‌تاپ حالت «هوشمند خودکار» (USB / Wireless Debugging) را بزنید.");
        } else if (running && vpnOn) {
            bannerLayout.setBackground(roundedRect(Color.parseColor("#10443B"), 10, 0));
            lblStatusTitle.setText("فعال — آماده اتصال لپ‌تاپ به VPN");
            lblStatusSub.setText("برنامه لپ‌تاپ در همین وای‌فای به‌صورت خودکار گوشی را پیدا می‌کند.");
        } else if (running) {
            bannerLayout.setBackground(roundedRect(Color.parseColor("#423418"), 10, 0));
            lblStatusTitle.setText("روشن — در انتظار VPN گوشی");
            lblStatusSub.setText("لطفاً VPN خود را در گوشی روشن کنید تا اشتراک شروع شود.");
        } else {
            bannerLayout.setBackground(roundedRect(Color.parseColor("#263144"), 10, 0));
            lblStatusTitle.setText("خاموش");
            lblStatusSub.setText("برای اشتراک‌گذاری VPN گوشی با لپ‌تاپ دکمه زیر را بزنید.");
        }

        valShareState.setText(running ? "فعال (پورت " + BridgeService.SOCKS_PORT + ")" : "خاموش");
        valShareState.setTextColor(running ? ACCENT_GREEN : TEXT_MUTED);

        valVpnState.setText(vpnOn ? "فعال و متصل" : "خاموش");
        valVpnState.setTextColor(vpnOn ? ACCENT_GREEN : ACCENT_AMBER);

        if (lanBlocked) {
            valLanAccessState.setText("مسدود توسط VPN (Bypass LAN خاموش)");
            valLanAccessState.setTextColor(ACCENT_AMBER);
        } else {
            valLanAccessState.setText(vpnOn ? "باز و آماده اتصال" : "آماده");
            valLanAccessState.setTextColor(vpnOn ? ACCENT_GREEN : TEXT_MUTED);
        }

        valLanAddr.setText(ip + ":" + BridgeService.SOCKS_PORT);
        valLanAddr.setTextColor(TEXT_PRIMARY);

        valPinCode.setText(requirePin ? pin : "غیرفعال (آزاد روی وای‌فای)");
        valPinCode.setTextColor(requirePin ? ACCENT_GREEN : ACCENT_AMBER);

        btnToggle.setText(running ? "خاموش کردن اشتراک VPN" : "روشن کردن اشتراک VPN");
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

    private TextView addRow(LinearLayout card, String label) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setPadding(0, dp(4), 0, dp(4));

        TextView val = new TextView(this);
        val.setTextColor(TEXT_PRIMARY);
        val.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f);
        val.setTypeface(null, Typeface.BOLD);
        val.setGravity(Gravity.START);
        LinearLayout.LayoutParams valLp = new LinearLayout.LayoutParams(
            0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
        row.addView(val, valLp);

        TextView key = new TextView(this);
        key.setText(label);
        key.setTextColor(TEXT_MUTED);
        key.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f);
        key.setGravity(Gravity.END);
        row.addView(key);

        card.addView(row);
        return val;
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
