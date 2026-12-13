package com.nearline.transfer;

import android.content.Context;
import android.net.wifi.WifiManager;
import android.os.SystemClock;
import java.io.Closeable;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.nio.charset.CodingErrorAction;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.Enumeration;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.Semaphore;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import javax.net.ssl.SSLServerSocket;
import javax.net.ssl.SSLSocket;
import org.json.JSONObject;

final class LanService implements Closeable {
    static final int TEXT_LIMIT = 32 * 1024;
    private static final int CONNECT_MS = 7000;
    private final Identity identity;
    private final String name;
    private final TransferStorage storage;
    private final Events events;
    private final AtomicBoolean closed = new AtomicBoolean();
    private final SSLServerSocket server;
    private final DatagramSocket discovery;
    private final WifiManager.MulticastLock multicast;
    private final ExecutorService connections = Executors.newCachedThreadPool();
    private final ScheduledExecutorService scheduler = Executors.newSingleThreadScheduledExecutor();
    private final Semaphore inboundSlots = new Semaphore(12);
    private final Set<Socket> active = ConcurrentHashMap.newKeySet();
    private final ConcurrentHashMap<String, Peer> peers = new ConcurrentHashMap<>();
    private final Set<InetAddress> direct = ConcurrentHashMap.newKeySet();
    private final Set<InetAddress> probing = ConcurrentHashMap.newKeySet();
    private volatile List<InterfaceAddress> networks = interfaces();
    private int beaconCount;

    static final class Peer {
        final String id, name;
        final InetAddress address;
        final int port;
        final long seen = SystemClock.elapsedRealtime();
        Peer(String id, String name, InetAddress address, int port) {
            this.id = id;
            this.name = name;
            this.address = address;
            this.port = port;
        }
    }

    interface Receiving {
        void progress(long copied);
        void finish(String savedAs, String error);
    }

    interface Events {
        Receiving file(String name, long length, String from);
        void text(String from, String text);
    }

    LanService(Context context, Identity identity, String name, TransferStorage storage, Events events) throws Exception {
        this.identity = identity;
        this.name = name;
        this.storage = storage;
        this.events = events;
        SSLServerSocket tcp = (SSLServerSocket) identity.context.getServerSocketFactory().createServerSocket();
        DatagramSocket udp = null;
        WifiManager.MulticastLock lock = null;
        try {
            tcp.setReuseAddress(true);
            tcp.bind(new InetSocketAddress("0.0.0.0", Protocol.PORT), 24);
            tcp.setNeedClientAuth(true);
            udp = new DatagramSocket(null);
            udp.setBroadcast(true);
            udp.bind(new InetSocketAddress("0.0.0.0", Protocol.PORT));
            WifiManager wifi = context.getApplicationContext().getSystemService(WifiManager.class);
            if (wifi != null) {
                lock = wifi.createMulticastLock("Nearline discovery");
                lock.setReferenceCounted(false);
                lock.acquire();
            }
        } catch (Exception failure) {
            quietClose(tcp);
            if (udp != null) udp.close();
            if (lock != null && lock.isHeld()) lock.release();
            throw failure;
        }
        server = tcp;
        discovery = udp;
        multicast = lock;
        connections.execute(this::accept);
        connections.execute(this::listen);
        scheduler.scheduleWithFixedDelay(this::beacon, 0, 1500, TimeUnit.MILLISECONDS);
    }

    List<Peer> peers() {
        long expired = SystemClock.elapsedRealtime() - 9000;
        peers.forEach((id, peer) -> { if (peer.seen < expired) peers.remove(id, peer); });
        List<Peer> result = new ArrayList<>(peers.values());
        result.sort(Comparator.comparing((Peer peer) -> peer.name, String.CASE_INSENSITIVE_ORDER).thenComparing(peer -> peer.id));
        return result;
    }

    Peer connect(InetAddress address) throws Exception {
        if (!local(address) || address.isLoopbackAddress()) throw new IOException("Enter a device address on this local network.");
        Peer peer = probe(address, Protocol.PORT);
        if (direct.size() < 20) direct.add(address);
        return peer;
    }

    String sendFile(Peer peer, TransferStorage.Source source, Protocol.Progress progress) throws Exception {
        return send(peer, "send", source.name, source.size, source.input, progress);
    }

    void sendText(Peer peer, String text) throws Exception {
        byte[] data = text.getBytes(StandardCharsets.UTF_8);
        if (data.length == 0 || data.length > TEXT_LIMIT) throw new IOException("Share up to 32 KB of text at a time.");
        send(peer, "text", null, data.length, new java.io.ByteArrayInputStream(data), ignored -> {});
    }

    private String send(Peer peer, String action, String file, long size, InputStream contents, Protocol.Progress progress) throws Exception {
        if (!local(peer.address)) throw new IOException("The destination is no longer on the local network.");
        try (Connection connected = dial(peer.address, peer.port, peer.id)) {
            SSLSocket socket = connected.socket;
            socket.setSoTimeout(Protocol.IDLE_MS);
            InputStream input = socket.getInputStream();
            OutputStream output = socket.getOutputStream();
            JSONObject request = request(action, size);
            if (file != null) request.put("FileName", file);
            Protocol.write(output, request);
            Protocol.expectOkay(Protocol.read(input));
            Protocol.copy(contents, output, size, progress);
            JSONObject response = Protocol.read(input);
            Protocol.expectOkay(response);
            return response.optString("SavedAs", file);
        }
    }

    private Peer probe(InetAddress address, int port) throws Exception {
        try (Connection connected = dial(address, port, null)) {
            SSLSocket socket = connected.socket;
            Protocol.write(socket.getOutputStream(), request("hello", Protocol.PORT));
            JSONObject reply = Protocol.read(socket.getInputStream());
            Protocol.expectOkay(reply);
            return observe(connected.fingerprint, reply.optString("Device", ""), address, port);
        }
    }

    private JSONObject request(String action, long size) throws Exception {
        return new JSONObject().put("Version", Protocol.VERSION).put("Action", action).put("Device", name).put("Size", size);
    }

    private Connection dial(InetAddress address, int port, String expected) throws Exception {
        SSLSocket socket = (SSLSocket) identity.context.getSocketFactory().createSocket();
        try {
            track(socket);
            socket.setTcpNoDelay(true);
            socket.setSoTimeout(CONNECT_MS);
            socket.connect(new InetSocketAddress(address, port), CONNECT_MS);
            socket.startHandshake();
            String id = Identity.fingerprint(socket.getSession().getPeerCertificates()[0]);
            if (identity.fingerprint.equals(id)) throw new IOException("That address belongs to this device.");
            if (expected != null && !expected.equals(id)) throw new IOException("The destination identity changed. Wait for the device to reappear.");
            return new Connection(socket, id);
        } catch (Exception failure) {
            active.remove(socket);
            quietClose(socket);
            throw failure;
        }
    }

    private void accept() {
        while (!closed.get()) {
            try {
                SSLSocket socket = (SSLSocket) server.accept();
                if (!local(socket.getInetAddress()) || !inboundSlots.tryAcquire()) {
                    quietClose(socket);
                    continue;
                }
                try {
                    track(socket);
                    connections.execute(() -> {
                        try (Connection ignored = new Connection(socket, null)) { handle(socket); }
                        catch (Exception ignored) { }
                        finally { inboundSlots.release(); }
                    });
                } catch (Exception ignored) {
                    active.remove(socket);
                    quietClose(socket);
                    inboundSlots.release();
                }
            } catch (IOException failure) {
                if (closed.get()) return;
                android.util.Log.w("Nearline", "Incoming connection failed", failure);
            }
        }
    }

    private void handle(SSLSocket socket) throws Exception {
        socket.setTcpNoDelay(true);
        socket.setSoTimeout(CONNECT_MS);
        socket.startHandshake();
        String fingerprint = Identity.fingerprint(socket.getSession().getPeerCertificates()[0]);
        InputStream input = socket.getInputStream();
        OutputStream output = socket.getOutputStream();
        JSONObject request = Protocol.read(input);
        if (request.optInt("Version") != Protocol.VERSION || identity.fingerprint.equals(fingerprint)) {
            Protocol.write(output, Protocol.reply(false).put("Error", "The devices could not connect with these versions or identities."));
            return;
        }
        String action = request.optString("Action");
        String from = Protocol.label(request.optString("Device"));
        long size = request.optLong("Size", -1);
        String file = request.optString("FileName", "");
        socket.setSoTimeout(Protocol.IDLE_MS);
        if ("hello".equals(action) && size > 0 && size <= 65535) {
            observe(fingerprint, from, socket.getInetAddress(), (int) size);
            Protocol.write(output, Protocol.reply(true).put("Device", name));
        } else if ("send".equals(action) && size >= 0 && Protocol.acceptable(file)) {
            receiveFile(input, output, from, file, size);
        } else if ("text".equals(action) && size > 0 && size <= TEXT_LIMIT) {
            Protocol.write(output, Protocol.reply(true));
            byte[] bytes = new byte[(int) size];
            new java.io.DataInputStream(input).readFully(bytes);
            String message = StandardCharsets.UTF_8.newDecoder()
                .onMalformedInput(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(bytes)).toString();
            events.text(from, message);
            Protocol.write(output, Protocol.reply(true));
        } else {
            Protocol.write(output, Protocol.reply(false).put("Error", "That transfer request is invalid."));
        }
    }

    private void receiveFile(InputStream input, OutputStream output, String from, String name, long size) throws Exception {
        Receiving transfer = events.file(name, size, from);
        boolean saved = false;
        try (TransferStorage.Destination file = storage.destination(name)) {
            try (OutputStream destination = file.open()) {
                Protocol.write(output, Protocol.reply(true));
                Protocol.copy(input, destination, size, transfer::progress);
            }
            if (closed.get()) throw new IOException("Ready was turned off.");
            String actual = file.commit();
            saved = true;
            transfer.finish(actual, null);
            Protocol.write(output, Protocol.reply(true).put("SavedAs", actual));
        } catch (Exception ex) {
            if (!saved) {
                transfer.finish(null, explain(ex, "The phone could not save the file."));
                Protocol.write(output, Protocol.reply(false).put("Error", "The phone could not save the file."));
            }
        }
    }

    private Peer observe(String id, String label, InetAddress address, int port) {
        Peer peer = new Peer(id, Protocol.label(label), address, port);
        peers.put(id, peer);
        return peer;
    }

    private void listen() {
        byte[] buffer = new byte[1025];
        while (!closed.get()) {
            DatagramPacket packet = new DatagramPacket(buffer, buffer.length);
            try {
                discovery.receive(packet);
                if (packet.getLength() > 1024 || !local(packet.getAddress())) continue;
                JSONObject data = new JSONObject(new String(packet.getData(), 0, packet.getLength(), StandardCharsets.UTF_8));
                String id = data.optString("Fingerprint").toUpperCase(Locale.ROOT);
                int port = data.optInt("Port");
                if (!"Nearline".equals(data.optString("App")) || data.optInt("Version") != Protocol.VERSION ||
                    !id.matches("[0-9A-F]{64}") || identity.fingerprint.equals(id) || port < 1 || port > 65535) continue;
                if (data.optBoolean("Ready")) observe(id, data.optString("Device"), packet.getAddress(), port);
                else peers.computeIfPresent(id, (key, current) -> current.address.equals(packet.getAddress()) ? null : current);
            } catch (Exception ignored) { }
        }
    }

    private void beacon() {
        if (closed.get()) return;
        networks = interfaces();
        announce(true);
        if (++beaconCount % 3 != 0) return;
        for (InetAddress address : direct) {
            if (!local(address) || !probing.add(address) || closed.get()) continue;
            try {
                connections.execute(() -> {
                    try { probe(address, Protocol.PORT); }
                    catch (Exception ignored) { }
                    finally { probing.remove(address); }
                });
            } catch (java.util.concurrent.RejectedExecutionException ignored) { probing.remove(address); }
        }
    }

    private void announce(boolean ready) {
        try {
            JSONObject announce = new JSONObject().put("App", "Nearline").put("Version", Protocol.VERSION)
                .put("Fingerprint", identity.fingerprint).put("Device", name).put("Port", Protocol.PORT).put("Ready", ready);
            byte[] bytes = announce.toString().getBytes(StandardCharsets.UTF_8);
            for (InterfaceAddress network : networks) {
                if (network.getBroadcast() == null) continue;
                try (DatagramSocket sender = new DatagramSocket(new InetSocketAddress(network.getAddress(), 0))) {
                    sender.setBroadcast(true);
                    sender.send(new DatagramPacket(bytes, bytes.length, network.getBroadcast(), Protocol.PORT));
                } catch (IOException ignored) { }
            }
        } catch (Exception ignored) { }
    }

    static String addressLabel() {
        List<InterfaceAddress> networks = interfaces();
        return networks.isEmpty() ? "No IPv4 connection" : networks.get(0).getAddress().getHostAddress();
    }

    private static List<InterfaceAddress> interfaces() {
        List<InterfaceAddress> wifi = new ArrayList<>();
        List<InterfaceAddress> ethernet = new ArrayList<>();
        try {
            Enumeration<NetworkInterface> interfaces = NetworkInterface.getNetworkInterfaces();
            while (interfaces != null && interfaces.hasMoreElements()) {
                NetworkInterface network = interfaces.nextElement();
                if (!network.isUp() || network.isLoopback()) continue;
                String name = network.getName();
                if (!(name.startsWith("wlan") || name.startsWith("wifi") || name.startsWith("eth") ||
                    name.startsWith("ap") || name.startsWith("swlan") || name.startsWith("en"))) continue;
                List<InterfaceAddress> group = name.startsWith("eth") || name.startsWith("en") ? ethernet : wifi;
                for (InterfaceAddress address : network.getInterfaceAddresses()) {
                    if (address.getAddress() instanceof Inet4Address && address.getNetworkPrefixLength() > 0 &&
                        address.getNetworkPrefixLength() < 32) group.add(address);
                }
            }
        } catch (Exception ignored) { }
        wifi.addAll(ethernet);
        return wifi;
    }

    private boolean local(InetAddress remote) {
        if (!(remote instanceof Inet4Address)) return false;
        if (remote.isLoopbackAddress()) return true;
        int source = ByteBuffer.wrap(remote.getAddress()).getInt();
        for (InterfaceAddress address : networks) {
            int mask = -1 << (32 - address.getNetworkPrefixLength());
            int candidate = ByteBuffer.wrap(address.getAddress().getAddress()).getInt();
            if ((source & mask) == (candidate & mask)) return true;
        }
        return false;
    }

    static String explain(Exception ex, String defaultText) {
        if (ex instanceof java.net.SocketTimeoutException) return "The connection timed out.";
        if (ex instanceof java.net.ConnectException) return "The destination couldn’t be reached. Check Ready and the firewall.";
        String message = ex.getMessage();
        return message == null || message.isEmpty() ? defaultText : message;
    }

    private void track(Socket socket) throws IOException {
        active.add(socket);
        if (closed.get()) {
            active.remove(socket);
            quietClose(socket);
            throw new IOException("Ready was turned off.");
        }
    }

    @Override public void close() {
        if (!closed.compareAndSet(false, true)) return;
        scheduler.shutdownNow();
        quietClose(server);
        discovery.close();
        for (Socket socket : active) quietClose(socket);
        connections.shutdownNow();
        if (multicast != null && multicast.isHeld()) multicast.release();
        announce(false);
    }

    private static void quietClose(Closeable socket) {
        try { socket.close(); } catch (IOException ignored) { }
    }

    private final class Connection implements AutoCloseable {
        final SSLSocket socket;
        final String fingerprint;
        Connection(SSLSocket socket, String fingerprint) {
            this.socket = socket;
            this.fingerprint = fingerprint;
        }
        @Override public void close() {
            active.remove(socket);
            quietClose(socket);
        }
    }
}
