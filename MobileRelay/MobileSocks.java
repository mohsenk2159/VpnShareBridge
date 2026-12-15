import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;

public final class MobileSocks {
    private static final int BUFFER_SIZE = 32768;
    private static final int CONNECT_TIMEOUT_MS = 10000;

    public static void main(String[] args) throws Exception {
        int port = args.length > 0 ? Integer.parseInt(args[0]) : 10899;
        InetAddress loopback = InetAddress.getByAddress(new byte[]{127, 0, 0, 1});
        ExecutorService pool = Executors.newCachedThreadPool();

        try (ServerSocket server = new ServerSocket(port, 128, loopback)) {
            System.out.println("READY:" + server.getLocalPort());
            System.out.flush();

            while (true) {
                Socket client = server.accept();
                pool.execute(() -> handleClient(client, pool));
            }
        }
    }

    private static void handleClient(Socket client, ExecutorService pool) {
        Socket upstream = null;
        try {
            client.setTcpNoDelay(true);
            client.setSoTimeout(15000);
            InputStream cin = client.getInputStream();
            OutputStream cout = client.getOutputStream();

            int ver = cin.read();
            int nMethods = cin.read();
            if (ver != 5 || nMethods <= 0) {
                return;
            }
            byte[] methods = readExact(cin, nMethods);
            boolean supportsNoAuth = false;
            for (byte m : methods) {
                if (m == 0) {
                    supportsNoAuth = true;
                    break;
                }
            }
            if (!supportsNoAuth) {
                cout.write(new byte[]{5, (byte) 0xFF});
                cout.flush();
                return;
            }
            cout.write(new byte[]{5, 0});
            cout.flush();

            byte[] reqHead = readExact(cin, 4);
            if (reqHead[0] != 5 || reqHead[1] != 1) {
                sendReply(cout, 7);
                return;
            }

            InetAddress targetAddr;
            int atyp = reqHead[3] & 0xFF;
            if (atyp == 1) {
                targetAddr = InetAddress.getByAddress(readExact(cin, 4));
            } else if (atyp == 4) {
                targetAddr = InetAddress.getByAddress(readExact(cin, 16));
            } else if (atyp == 3) {
                int len = cin.read();
                if (len <= 0) {
                    sendReply(cout, 1);
                    return;
                }
                String host = new String(readExact(cin, len), StandardCharsets.UTF_8);
                targetAddr = resolvePreferred(host);
            } else {
                sendReply(cout, 8);
                return;
            }

            byte[] portBytes = readExact(cin, 2);
            int targetPort = ((portBytes[0] & 0xFF) << 8) | (portBytes[1] & 0xFF);

            client.setSoTimeout(0);

            upstream = new Socket();
            upstream.setTcpNoDelay(true);
            upstream.connect(new InetSocketAddress(targetAddr, targetPort), CONNECT_TIMEOUT_MS);

            sendReply(cout, 0);

            InputStream uin = upstream.getInputStream();
            OutputStream uout = upstream.getOutputStream();

            final Socket finalUpstream = upstream;
            Future<?> upFuture = pool.submit(() -> pump(cin, uout, finalUpstream));
            pump(uin, cout, client);
            upFuture.get();
        } catch (Exception ignored) {
            try {
                OutputStream cout = client.getOutputStream();
                sendReply(cout, 5);
            } catch (Exception ignored2) {
            }
        } finally {
            closeQuietly(upstream);
            closeQuietly(client);
        }
    }

    private static InetAddress resolvePreferred(String host) throws IOException {
        InetAddress[] all = InetAddress.getAllByName(host);
        for (InetAddress addr : all) {
            if (addr instanceof Inet4Address) {
                return addr;
            }
        }
        return all[0];
    }

    private static void pump(InputStream in, OutputStream out, Socket outSocket) {
        byte[] buf = new byte[BUFFER_SIZE];
        try {
            int n;
            while ((n = in.read(buf)) > 0) {
                out.write(buf, 0, n);
                out.flush();
            }
        } catch (IOException ignored) {
        } finally {
            try {
                outSocket.shutdownOutput();
            } catch (IOException ignored) {
            }
        }
    }

    private static byte[] readExact(InputStream in, int len) throws IOException {
        byte[] buf = new byte[len];
        int off = 0;
        while (off < len) {
            int n = in.read(buf, off, len - off);
            if (n <= 0) {
                throw new EOFException();
            }
            off += n;
        }
        return buf;
    }

    private static void sendReply(OutputStream out, int rep) throws IOException {
        out.write(new byte[]{5, (byte) rep, 0, 1, 0, 0, 0, 0, 0, 0});
        out.flush();
    }

    private static void closeQuietly(Socket s) {
        if (s != null) {
            try {
                s.close();
            } catch (IOException ignored) {
            }
        }
    }
}
