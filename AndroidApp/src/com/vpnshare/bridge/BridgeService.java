package com.vpnshare.bridge;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ServiceInfo;
import android.net.ConnectivityManager;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.RouteInfo;
import android.net.nsd.NsdManager;
import android.net.nsd.NsdServiceInfo;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.IBinder;
import android.os.PowerManager;

import org.json.JSONObject;

import java.io.InputStream;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.NetworkInterface;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.Collections;

public final class BridgeService extends Service {
    public static final String ACTION_START = "com.vpnshare.bridge.START";
    public static final String ACTION_STOP = "com.vpnshare.bridge.STOP";
    public static final String ACTION_REFRESH_LANG = "com.vpnshare.bridge.REFRESH_LANG";
    public static final String ACTION_STATE_CHANGED = "com.vpnshare.bridge.STATE_CHANGED";

    public static final String PREFS_NAME = "bridge_prefs";
    public static final String KEY_PIN = "pin";
    public static final String KEY_REQUIRE_PIN = "require_pin";
    public static final String KEY_LANG = "lang";

    public static final int SOCKS_PORT = 10880;
    public static final int STATUS_PORT = 10881;
    public static final int DISCOVERY_PORT = 45880;

    private static final String CHANNEL_ID = "vpnshare_bridge_channel";
    private static final int NOTIFICATION_ID = 101;
    private static final String DISCOVER_MAGIC = "VPNSHARE_DISCOVER_V1";

    public static volatile boolean isRunning = false;
    public static volatile String currentIp = "";

    private Socks5Server socksServer;
    private ServerSocket statusServerSocket;
    private Thread statusThread;
    private DatagramSocket discoverySocket;
    private Thread discoveryThread;
    private volatile boolean discoveryRunning;

    private NsdManager nsdManager;
    private NsdManager.RegistrationListener nsdListener;
    private ConnectivityManager.NetworkCallback vpnCallback;

    private WifiManager.WifiLock wifiLock;
    private WifiManager.MulticastLock multicastLock;
    private PowerManager.WakeLock wakeLock;

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && ACTION_STOP.equals(intent.getAction())) {
            stopBridge();
            stopSelf();
            return START_NOT_STICKY;
        }
        if (intent != null && ACTION_REFRESH_LANG.equals(intent.getAction())) {
            if (isRunning) {
                updateNotification();
            }
            return START_STICKY;
        }

        startBridge();
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        stopBridge();
        super.onDestroy();
    }

    private void startBridge() {
        if (isRunning) {
            updateNotification();
            notifyUi();
            return;
        }

        SharedPreferences prefs = getSharedPreferences(PREFS_NAME, MODE_PRIVATE);
        boolean requirePin = prefs.getBoolean(KEY_REQUIRE_PIN, true);
        String pin = prefs.getString(KEY_PIN, "123456");

        createNotificationChannel();
        Notification notification = buildNotification();
        if (Build.VERSION.SDK_INT >= 29) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC);
        } else {
            startForeground(NOTIFICATION_ID, notification);
        }

        acquireLocks();
        currentIp = getLanIpv4Address();

        try {
            socksServer = new Socks5Server(SOCKS_PORT, requirePin, pin);
            socksServer.start();
        } catch (Exception e) {
            stopBridge();
            stopSelf();
            return;
        }

        startDiscoveryResponder(requirePin);
        startTcpStatusResponder(requirePin);
        registerNsdService(requirePin);
        registerVpnMonitor();

        isRunning = true;
        updateNotification();
        notifyUi();
    }

    private void stopBridge() {
        isRunning = false;
        discoveryRunning = false;

        if (discoverySocket != null) {
            discoverySocket.close();
            discoverySocket = null;
        }
        if (discoveryThread != null) {
            discoveryThread.interrupt();
            discoveryThread = null;
        }
        if (statusServerSocket != null) {
            try {
                statusServerSocket.close();
            } catch (Exception ignored) {
            }
            statusServerSocket = null;
        }
        if (statusThread != null) {
            statusThread.interrupt();
            statusThread = null;
        }
        if (socksServer != null) {
            socksServer.stop();
            socksServer = null;
        }

        unregisterNsdService();
        unregisterVpnMonitor();
        releaseLocks();
        notifyUi();
    }

    private void startDiscoveryResponder(boolean requirePin) {
        discoveryRunning = true;
        discoveryThread = new Thread(() -> {
            try {
                DatagramSocket sock = new DatagramSocket(null);
                sock.setReuseAddress(true);
                sock.setBroadcast(true);
                sock.bind(new InetSocketAddress(DISCOVERY_PORT));
                discoverySocket = sock;

                byte[] buf = new byte[512];
                while (discoveryRunning) {
                    DatagramPacket pkt = new DatagramPacket(buf, buf.length);
                    sock.receive(pkt);
                    String msg = new String(pkt.getData(), pkt.getOffset(), pkt.getLength(), StandardCharsets.UTF_8).trim();
                    if (!DISCOVER_MAGIC.equals(msg)) {
                        continue;
                    }

                    String ip = getLanIpv4Address();
                    currentIp = ip;
                    byte[] replyBytes = buildStatusJson(ip, requirePin).getBytes(StandardCharsets.UTF_8);
                    DatagramPacket reply = new DatagramPacket(
                        replyBytes, replyBytes.length, pkt.getAddress(), pkt.getPort());
                    sock.send(reply);
                }
            } catch (Exception ignored) {
                // Socket closed cleanly on stop.
            }
        }, "VpnShare-Discovery");
        discoveryThread.start();
    }

    private void startTcpStatusResponder(boolean requirePin) {
        statusThread = new Thread(() -> {
            try {
                ServerSocket ss = new ServerSocket();
                ss.setReuseAddress(true);
                ss.bind(new InetSocketAddress(STATUS_PORT), 32);
                statusServerSocket = ss;

                while (discoveryRunning) {
                    Socket client = ss.accept();
                    new Thread(() -> {
                        try (Socket s = client) {
                            s.setSoTimeout(2000);
                            InputStream in = s.getInputStream();
                            byte[] reqBuf = new byte[256];
                            in.read(reqBuf);

                            String ip = getLanIpv4Address();
                            currentIp = ip;
                            byte[] body = buildStatusJson(ip, requirePin).getBytes(StandardCharsets.UTF_8);
                            String headers =
                                "HTTP/1.1 200 OK\r\n" +
                                "Content-Type: application/json; charset=utf-8\r\n" +
                                "Content-Length: " + body.length + "\r\n" +
                                "Connection: close\r\n\r\n";
                            OutputStream out = s.getOutputStream();
                            out.write(headers.getBytes(StandardCharsets.US_ASCII));
                            out.write(body);
                            out.flush();
                        } catch (Exception ignored) {
                        }
                    }, "VpnShare-StatusClient").start();
                }
            } catch (Exception ignored) {
                // Socket closed cleanly on stop.
            }
        }, "VpnShare-TcpStatus");
        statusThread.start();
    }

    private String buildStatusJson(String ip, boolean requirePin) throws Exception {
        JSONObject json = new JSONObject();
        json.put("proto", "vpnshare-companion-v1");
        json.put("name", Build.MODEL);
        json.put("ip", ip);
        json.put("socksPort", SOCKS_PORT);
        json.put("vpnActive", checkVpnActive(this));
        json.put("lanBlockedByVpn", isLanBlockedByActiveVpn(this));
        json.put("authRequired", requirePin);
        return json.toString();
    }

    private void registerNsdService(boolean requirePin) {
        try {
            nsdManager = (NsdManager) getSystemService(Context.NSD_SERVICE);
            if (nsdManager == null) {
                return;
            }
            NsdServiceInfo info = new NsdServiceInfo();
            info.setServiceName("VpnShareBridge-" + Build.MODEL);
            info.setServiceType("_vpnshare._tcp.");
            info.setPort(SOCKS_PORT);
            info.setAttribute("ver", "1");
            info.setAttribute("vpn", checkVpnActive(this) ? "1" : "0");
            info.setAttribute("auth", requirePin ? "1" : "0");

            nsdListener = new NsdManager.RegistrationListener() {
                @Override public void onServiceRegistered(NsdServiceInfo serviceInfo) {}
                @Override public void onRegistrationFailed(NsdServiceInfo serviceInfo, int errorCode) {}
                @Override public void onServiceUnregistered(NsdServiceInfo serviceInfo) {}
                @Override public void onUnregistrationFailed(NsdServiceInfo serviceInfo, int errorCode) {}
            };
            nsdManager.registerService(info, NsdManager.PROTOCOL_DNS_SD, nsdListener);
        } catch (Exception ignored) {
        }
    }

    private void unregisterNsdService() {
        if (nsdManager != null && nsdListener != null) {
            try {
                nsdManager.unregisterService(nsdListener);
            } catch (Exception ignored) {
            }
        }
        nsdListener = null;
    }

    private void registerVpnMonitor() {
        try {
            ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm == null) {
                return;
            }
            NetworkRequest req = new NetworkRequest.Builder()
                .addTransportType(NetworkCapabilities.TRANSPORT_VPN)
                .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                .build();
            vpnCallback = new ConnectivityManager.NetworkCallback() {
                @Override
                public void onAvailable(Network network) {
                    updateNotification();
                    notifyUi();
                }

                @Override
                public void onLost(Network network) {
                    updateNotification();
                    notifyUi();
                }

                @Override
                public void onLinkPropertiesChanged(Network network, LinkProperties linkProperties) {
                    updateNotification();
                    notifyUi();
                }
            };
            cm.registerNetworkCallback(req, vpnCallback);
        } catch (Exception ignored) {
        }
    }

    private void unregisterVpnMonitor() {
        if (vpnCallback != null) {
            try {
                ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
                if (cm != null) {
                    cm.unregisterNetworkCallback(vpnCallback);
                }
            } catch (Exception ignored) {
            }
            vpnCallback = null;
        }
    }

    private void acquireLocks() {
        try {
            WifiManager wm = (WifiManager) getApplicationContext().getSystemService(Context.WIFI_SERVICE);
            if (wm != null) {
                wifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "VpnShareBridge:WifiLock");
                wifiLock.setReferenceCounted(false);
                wifiLock.acquire();

                multicastLock = wm.createMulticastLock("VpnShareBridge:MulticastLock");
                multicastLock.setReferenceCounted(false);
                multicastLock.acquire();
            }
            PowerManager pm = (PowerManager) getSystemService(Context.POWER_SERVICE);
            if (pm != null) {
                wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "VpnShareBridge:WakeLock");
                wakeLock.setReferenceCounted(false);
                wakeLock.acquire();
            }
        } catch (Exception ignored) {
        }
    }

    private void releaseLocks() {
        try {
            if (wifiLock != null && wifiLock.isHeld()) wifiLock.release();
        } catch (Exception ignored) {}
        try {
            if (multicastLock != null && multicastLock.isHeld()) multicastLock.release();
        } catch (Exception ignored) {}
        try {
            if (wakeLock != null && wakeLock.isHeld()) wakeLock.release();
        } catch (Exception ignored) {}
        wifiLock = null;
        multicastLock = null;
        wakeLock = null;
    }

    private void createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= 26) {
            NotificationChannel ch = new NotificationChannel(
                CHANNEL_ID,
                "VpnShare Bridge",
                NotificationManager.IMPORTANCE_LOW);
            NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
            if (nm != null) {
                nm.createNotificationChannel(ch);
            }
        }
    }

    private Notification buildNotification() {
        int immFlag = Build.VERSION.SDK_INT >= 23 ? PendingIntent.FLAG_IMMUTABLE : 0;

        Intent openIntent = new Intent(this, MainActivity.class);
        PendingIntent openPi = PendingIntent.getActivity(this, 0, openIntent, immFlag);

        Intent stopIntent = new Intent(this, BridgeService.class);
        stopIntent.setAction(ACTION_STOP);
        PendingIntent stopPi = PendingIntent.getService(this, 1, stopIntent, immFlag);

        boolean en = isEnglish(this);
        String ip = getLanIpv4Address();
        boolean vpnOn = checkVpnActive(this);
        boolean lanBlocked = vpnOn && isLanBlockedByActiveVpn(this);
        String text = vpnOn
            ? (lanBlocked
                ? (en
                    ? "Warning: Enable \"Bypass LAN\" in your VPN app (" + ip + ")"
                    : "هشدار: گزینه Bypass LAN در تنظیمات VPN خاموش است (" + ip + ")")
                : (en
                    ? "Phone VPN ready on " + ip + ":" + SOCKS_PORT
                    : "VPN گوشی فعال و آماده روی " + ip + ":" + SOCKS_PORT))
            : (en
                ? "Waiting for phone VPN (" + ip + ":" + SOCKS_PORT + ")"
                : "در انتظار روشن شدن VPN روی گوشی (" + ip + ":" + SOCKS_PORT + ")");

        Notification.Builder builder = Build.VERSION.SDK_INT >= 26
            ? new Notification.Builder(this, CHANNEL_ID)
            : new Notification.Builder(this);

        return builder
            .setContentTitle(en ? "VpnShare Bridge is active" : "VpnShare Bridge فعال است")
            .setContentText(text)
            .setSmallIcon(android.R.drawable.stat_sys_upload_done)
            .setContentIntent(openPi)
            .setOngoing(true)
            .addAction(android.R.drawable.ic_menu_close_clear_cancel, en ? "Stop" : "خاموش کردن", stopPi)
            .build();
    }

    public static boolean isEnglish(Context ctx) {
        SharedPreferences prefs = ctx.getSharedPreferences(PREFS_NAME, MODE_PRIVATE);
        return "en".equalsIgnoreCase(prefs.getString(KEY_LANG, "fa"));
    }

    private void updateNotification() {
        if (!isRunning) {
            return;
        }
        NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm != null) {
            nm.notify(NOTIFICATION_ID, buildNotification());
        }
    }

    private void notifyUi() {
        Intent i = new Intent(ACTION_STATE_CHANGED);
        i.setPackage(getPackageName());
        sendBroadcast(i);
    }

    public static boolean checkVpnActive(Context ctx) {
        try {
            ConnectivityManager cm = (ConnectivityManager) ctx.getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm == null) return false;
            Network[] networks = cm.getAllNetworks();
            for (Network n : networks) {
                NetworkCapabilities nc = cm.getNetworkCapabilities(n);
                if (nc != null && nc.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) {
                    return true;
                }
            }
        } catch (Exception ignored) {
        }
        return false;
    }

    public static boolean isLanBlockedByActiveVpn(Context ctx) {
        try {
            String lanIp = getLanIpv4Address();
            if (lanIp.isEmpty() || "0.0.0.0".equals(lanIp)) {
                return false;
            }
            InetAddress lanAddr = InetAddress.getByName(lanIp);
            if (!(lanAddr instanceof Inet4Address)) {
                return false;
            }
            int targetIp = ipv4ToInt(lanAddr.getAddress());

            ConnectivityManager cm = (ConnectivityManager) ctx.getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm == null) return false;
            for (Network n : cm.getAllNetworks()) {
                NetworkCapabilities nc = cm.getNetworkCapabilities(n);
                if (nc == null || !nc.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) {
                    continue;
                }
                LinkProperties lp = cm.getLinkProperties(n);
                if (lp == null) continue;

                int bestIncludePrefix = -1;
                int bestExcludePrefix = -1;
                for (RouteInfo route : lp.getRoutes()) {
                    if (route.getDestination() == null || !(route.getDestination().getAddress() instanceof Inet4Address)) {
                        continue;
                    }
                    int prefix = route.getDestination().getPrefixLength();
                    int netIp = ipv4ToInt(route.getDestination().getAddress().getAddress());
                    int mask = prefix == 0 ? 0 : (0xFFFFFFFF << (32 - prefix));
                    if ((targetIp & mask) != (netIp & mask)) {
                        continue;
                    }
                    boolean isThrow = Build.VERSION.SDK_INT >= 33 && route.getType() == RouteInfo.RTN_THROW;
                    if (isThrow) {
                        if (prefix > bestExcludePrefix) bestExcludePrefix = prefix;
                    } else {
                        if (prefix > bestIncludePrefix) bestIncludePrefix = prefix;
                    }
                }
                if (bestIncludePrefix >= 0 && bestIncludePrefix > bestExcludePrefix) {
                    return true;
                }
            }
        } catch (Exception ignored) {
        }
        return false;
    }

    private static int ipv4ToInt(byte[] b) {
        return ((b[0] & 0xFF) << 24) | ((b[1] & 0xFF) << 16) | ((b[2] & 0xFF) << 8) | (b[3] & 0xFF);
    }

    public static String getLanIpv4Address() {
        String fallback = "";
        try {
            for (NetworkInterface nif : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!nif.isUp() || nif.isLoopback()) {
                    continue;
                }
                String name = nif.getName().toLowerCase();
                if (name.startsWith("tun") || name.startsWith("ppp") || name.startsWith("rmnet") || name.startsWith("epdg")) {
                    continue;
                }
                for (InetAddress addr : Collections.list(nif.getInetAddresses())) {
                    if (addr instanceof Inet4Address && !addr.isLoopbackAddress()) {
                        String host = addr.getHostAddress();
                        if (name.startsWith("wlan") || name.startsWith("swlan") || name.startsWith("ap")) {
                            return host;
                        }
                        if (fallback.isEmpty()) {
                            fallback = host;
                        }
                    }
                }
            }
        } catch (Exception ignored) {
        }
        return fallback.isEmpty() ? "0.0.0.0" : fallback;
    }
}
