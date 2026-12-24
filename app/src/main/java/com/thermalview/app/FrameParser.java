package com.thermalview.app;

import java.nio.charset.StandardCharsets;
import java.util.Arrays;

/**
 * Reassembles camera frames from USB chunks. Little-endian 28-byte header:
 * 0 magic EF BE 00 00, 8 payload size, 12 thermal size, 16 JPEG size, 20 status size.
 * Thermal data is a run of 164-byte packets: 4 bytes of packet header, then 80 16-bit pixels.
 * A 160x120 sensor sends two packets per row; an 80x60 one sends one.
 */
public final class FrameParser {
    public static final class Frame {
        public int width, height;
        public int[] raw;
        public byte[] jpeg;
        public String status;
        public boolean calibrating;
    }
    public interface Listener { void onFrame(Frame f); }

    static final int HEADER = 28, PACKET = 164, PACKET_PIXELS = 80, MAX = 4 << 20;
    private byte[] buf = new byte[1 << 20];
    private int len;
    private final Listener listener;
    public volatile String lastSizes = "none";
    public volatile int rejected;

    public FrameParser(Listener l) { listener = l; }
    public void reset() { len = 0; }

    public void feed(byte[] d, int n) {
        if (isMagic(d, 0, n) && len > 0) { rejected++; len = 0; } // previous frame was cut short
        if (len + n > MAX) { rejected++; len = 0; }
        if (n > MAX) return;
        if (len + n > buf.length) buf = Arrays.copyOf(buf, Math.max(len + n, buf.length * 2));
        System.arraycopy(d, 0, buf, len, n);
        len += n;
        while (true) {
            int s = 0;
            while (s < len && !isMagic(buf, s, len) && !(len - s < 4 && prefix(s))) s++;
            if (s > 0) drop(s);
            if (len < HEADER) return;
            long payload = u32(8), th = u32(12), jp = u32(16), st = u32(20);
            if (payload > MAX - HEADER || th + jp + st > payload) { rejected++; drop(4); continue; }
            int total = HEADER + (int) payload;
            if (len < total) return;
            Frame f = decode((int) th, (int) jp, (int) st);
            drop(total);
            if (f != null) listener.onFrame(f); else rejected++;
        }
    }

    private Frame decode(int th, int jp, int st) {
        lastSizes = "thermal " + th + ", photo " + jp + ", status " + st;
        Frame f = new Frame();
        int perRow;
        if (th >= 240 * PACKET) { f.width = 160; f.height = 120; perRow = 2; }
        else if (th >= 60 * PACKET) { f.width = 80; f.height = 60; perRow = 1; }
        else return null;
        f.raw = new int[f.width * f.height];
        int o = 0;
        for (int p = 0; p < f.height * perRow; p++) {
            int b = HEADER + p * PACKET + 4;
            for (int i = 0; i < PACKET_PIXELS; i++, b += 2)
                f.raw[o++] = (buf[b] & 255) | (buf[b + 1] & 255) << 8;
        }
        int j = HEADER + th;
        f.jpeg = Arrays.copyOfRange(buf, j, j + jp);
        f.status = new String(buf, j + jp, st, StandardCharsets.UTF_8).trim();
        f.calibrating = f.status.contains("\"FFC\"");
        return f;
    }

    private void drop(int n) { System.arraycopy(buf, n, buf, 0, len - n); len -= n; }
    private boolean prefix(int s) {
        return buf[s] == (byte) 0xEF && (len - s < 2 || buf[s + 1] == (byte) 0xBE) && (len - s < 3 || buf[s + 2] == 0);
    }
    private long u32(int o) {
        return (buf[o] & 255L) | (buf[o + 1] & 255L) << 8 | (buf[o + 2] & 255L) << 16 | (buf[o + 3] & 255L) << 24;
    }
    private static boolean isMagic(byte[] b, int o, int n) {
        return n - o >= 4 && b[o] == (byte) 0xEF && b[o + 1] == (byte) 0xBE && b[o + 2] == 0 && b[o + 3] == 0;
    }
}
