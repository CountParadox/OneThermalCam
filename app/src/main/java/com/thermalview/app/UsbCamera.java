package com.thermalview.app;

import android.hardware.usb.*;
import android.util.Log;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.TimeoutException;

/** Talks to the FLIR One over USB: endpoint 1 = messages, 3 = files, 5 = frames. */
final class UsbCamera extends Thread {
    static final int VENDOR = 0x09CB, PRODUCT = 0x1996;
    private static final java.util.regex.Pattern BATTERY = java.util.regex.Pattern.compile("\"percentage\":(\\d{1,3})");
    interface Listener {
        void onFrame(FrameParser.Frame f);
        void onState(String message);
        void onBattery(int percent);
    }
    private final UsbManager manager;
    private final UsbDevice device;
    private final Listener listener;
    private final FrameParser parser;
    private volatile boolean running = true;
    private volatile long frames;
    private final StringBuilder log = new StringBuilder();

    UsbCamera(UsbManager m, UsbDevice d, Listener l) {
        super("usb-camera");
        manager = m; device = d; listener = l;
        parser = new FrameParser(f -> { frames++; if (running) listener.onFrame(f); });
    }

    static boolean matches(UsbDevice d) { return d.getVendorId() == VENDOR && d.getProductId() == PRODUCT; }

    /** Stops streaming and waits briefly so the camera can be reopened straight away. */
    void shutdown() {
        running = false;
        try { join(1500); } catch (InterruptedException e) { Thread.currentThread().interrupt(); }
    }

    String report() {
        synchronized (log) {
            return "Frames: " + frames + "\nRejected: " + parser.rejected + "\nLast frame: " + parser.lastSizes + "\n" + log;
        }
    }
    private void note(String s) {
        Log.i("ThermalView", s);
        synchronized (log) { if (log.length() < 6000) log.append(s).append('\n'); }
    }

    @Override public void run() {
        for (int i = 0; i < device.getConfigurationCount(); i++) {
            UsbConfiguration c = device.getConfiguration(i);
            note("Config " + c.getId() + ": " + c.getInterfaceCount() + " interfaces");
        }
        // First use the configuration Android chose (as FLIR's own SDK did). If silent, select it explicitly.
        for (int attempt = 0; running; attempt++) {
            listener.onState("Starting camera\u2026");
            try {
                session(attempt % 2 == 1);
            } catch (Exception e) {
                note("Error: " + e);
                if (running) listener.onState("Camera error: " + e.getMessage());
            }
            for (int i = 0; i < 10 && running; i++) nap(100);
        }
    }

    private void session(boolean selectConfig) throws Exception {
        UsbDeviceConnection c = manager.openDevice(device);
        if (c == null) throw new Exception("could not open it");
        List<UsbInterface> claimed = new ArrayList<>();
        List<UsbRequest> requests = new ArrayList<>();
        try {
            if (selectConfig) {
                UsbConfiguration cfg = findConfig();
                if (cfg != null) note("Select config " + cfg.getId() + ": " + c.setConfiguration(cfg));
            }
            UsbEndpoint[] in = new UsbEndpoint[6];
            for (int i = 0; i < device.getInterfaceCount(); i++) {
                UsbInterface f = device.getInterface(i);
                boolean wanted = false;
                for (int e = 0; e < f.getEndpointCount(); e++) {
                    UsbEndpoint ep = f.getEndpoint(e);
                    int n = ep.getEndpointNumber();
                    if (ep.getDirection() == UsbConstants.USB_DIR_IN && ep.getType() == UsbConstants.USB_ENDPOINT_XFER_BULK
                            && (n == 1 || n == 3 || n == 5) && in[n] == null) { in[n] = ep; wanted = true; }
                }
                if (wanted) {
                    boolean ok = c.claimInterface(f, true);
                    note("Interface " + f.getId() + "/" + f.getAlternateSetting() + " claimed: " + ok);
                    if (ok) claimed.add(f);
                }
            }
            if (in[5] == null) throw new Exception("no video channel found");
            toggle(c, 2, false); toggle(c, 1, false);
            toggle(c, 1, true); toggle(c, 2, true);
            parser.reset();
            for (int n = 1; n <= 5; n += 2) {
                if (in[n] == null) continue;
                UsbRequest r = new UsbRequest();
                if (!r.initialize(c, in[n])) { note("Endpoint " + n + " failed to open"); r.close(); continue; }
                ByteBuffer b = ByteBuffer.allocateDirect(n == 5 ? 131072 : 16384);
                r.setClientData(new Object[]{n, b});
                requests.add(r);
                if (!r.queue(b)) throw new Exception("could not read channel " + n);
            }
            pump(c);
        } finally {
            toggle(c, 2, false); toggle(c, 1, false);
            for (UsbRequest r : requests) { r.cancel(); r.close(); }
            for (UsbInterface f : claimed) c.releaseInterface(f);
            c.close();
        }
    }

    private void pump(UsbDeviceConnection c) throws Exception {
        byte[] chunk = new byte[131072];
        long lastFrames = frames, lastProgress = System.nanoTime();
        while (running) {
            if (frames != lastFrames) { lastFrames = frames; lastProgress = System.nanoTime(); }
            if (System.nanoTime() - lastProgress > 6_000_000_000L) throw new Exception("no picture yet, retrying");
            UsbRequest r;
            try { r = c.requestWait(500); } catch (TimeoutException e) { continue; }
            if (r == null) throw new Exception("connection lost");
            Object[] tag = (Object[]) r.getClientData();
            if (tag == null) continue;
            int n = (Integer) tag[0];
            ByteBuffer b = (ByteBuffer) tag[1];
            b.flip();
            int size = b.remaining();
            b.get(chunk, 0, size);
            b.clear();
            if (!r.queue(b)) throw new Exception("connection lost");
            if (n == 5) parser.feed(chunk, size);
            else if (size > 0) {
                String s = new String(chunk, 0, size, StandardCharsets.UTF_8);
                java.util.regex.Matcher m = BATTERY.matcher(s);
                if (m.find()) listener.onBattery(Integer.parseInt(m.group(1)));
                if (!s.contains("batteryVoltageUpdate")) note("Ch" + n + ": " + new String(chunk, 0, Math.min(size, 300), StandardCharsets.UTF_8)
                    .replaceAll("[^\\x20-\\x7e]+", " ").trim());
            }
        }
    }

    private UsbConfiguration findConfig() {
        for (int i = 0; i < device.getConfigurationCount(); i++) {
            UsbConfiguration cfg = device.getConfiguration(i);
            for (int k = 0; k < cfg.getInterfaceCount(); k++)
                for (int e = 0; e < cfg.getInterface(k).getEndpointCount(); e++)
                    if (cfg.getInterface(k).getEndpoint(e).getAddress() == 0x85) return cfg;
        }
        return null;
    }

    /** Standard SET_INTERFACE request: alternate setting 1 starts a channel, 0 stops it. */
    private void toggle(UsbDeviceConnection c, int iface, boolean on) {
        byte[] data = new byte[2];
        int r = c.controlTransfer(0x01, 0x0B, on ? 1 : 0, iface, data, on && iface == 2 ? 2 : 0, 200);
        if (on) note("Start channel " + iface + ": " + r);
    }
    private static void nap(long ms) { try { Thread.sleep(ms); } catch (InterruptedException e) { Thread.currentThread().interrupt(); } }
}
