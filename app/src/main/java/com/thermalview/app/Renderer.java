package com.thermalview.app;

import java.util.Arrays;

/** Turns temperatures into a smooth 640x480 picture. No Android classes, so it can be tested on a PC. */
public final class Renderer {
    public static final int W = 640, H = 480;
    public final int[] pixels = new int[W * H];
    public float lo = 20, hi = 30;      // displayed range
    public boolean locked;
    public int hotIndex, coldIndex;
    private boolean haveRange;
    private float[] sorted = new float[0], rows = new float[0];

    /** detail: optional W*H brightness offsets from the ordinary camera. */
    public void render(float[] t, int w, int h, int[] palette, float[] detail) {
        measure(t);
        if (rows.length != W * h) rows = new float[W * h];
        int[] ix = new int[W * 4], iy = new int[H * 4];
        float[] wx = new float[W * 4], wy = new float[H * 4];
        weights(W, w, ix, wx); weights(H, h, iy, wy);
        for (int y = 0; y < h; y++)
            for (int x = 0, k = 0; x < W; x++, k += 4)
                rows[y * W + x] = t[y * w + ix[k]] * wx[k] + t[y * w + ix[k + 1]] * wx[k + 1]
                        + t[y * w + ix[k + 2]] * wx[k + 2] + t[y * w + ix[k + 3]] * wx[k + 3];
        float scale = 255f / Math.max(0.1f, hi - lo);
        for (int y = 0; y < H; y++) {
            int k = y * 4, a = iy[k] * W, b = iy[k + 1] * W, c = iy[k + 2] * W, d = iy[k + 3] * W;
            for (int x = 0; x < W; x++) {
                float v = rows[a + x] * wy[k] + rows[b + x] * wy[k + 1] + rows[c + x] * wy[k + 2] + rows[d + x] * wy[k + 3];
                int i = (int) ((v - lo) * scale);
                int p = palette[i < 0 ? 0 : Math.min(i, 255)];
                if (detail != null) {
                    int e = (int) detail[y * W + x];
                    p = 0xFF000000 | clamp((p >> 16 & 255) + e) << 16 | clamp((p >> 8 & 255) + e) << 8 | clamp((p & 255) + e);
                }
                pixels[y * W + x] = p;
            }
        }
    }

    private void measure(float[] t) {
        hotIndex = coldIndex = 0;
        for (int i = 1; i < t.length; i++) {
            if (t[i] > t[hotIndex]) hotIndex = i;
            if (t[i] < t[coldIndex]) coldIndex = i;
        }
        if (locked) return;
        if (sorted.length != t.length) sorted = new float[t.length];
        System.arraycopy(t, 0, sorted, 0, t.length);
        Arrays.sort(sorted);
        float a = sorted[t.length / 200], b = sorted[t.length - 1 - t.length / 1000];
        if (b - a < 3) { float m = (a + b) / 2; a = m - 1.5f; b = m + 1.5f; } // don't amplify noise
        float k = haveRange && Math.abs(a - lo) + Math.abs(b - hi) < 20 ? 0.35f : 1f;
        lo += (a - lo) * k; hi += (b - hi) * k;
        haveRange = true;
    }

    private static void weights(int out, int in, int[] idx, float[] wt) {
        for (int i = 0; i < out; i++) {
            float s = (i + 0.5f) * in / out - 0.5f;
            int b = (int) Math.floor(s);
            float f = s - b, f2 = f * f, f3 = f2 * f;
            for (int k = 0; k < 4; k++) idx[i * 4 + k] = Math.max(0, Math.min(in - 1, b - 1 + k));
            wt[i * 4] = 0.5f * (-f3 + 2 * f2 - f);
            wt[i * 4 + 1] = 0.5f * (3 * f3 - 5 * f2 + 2);
            wt[i * 4 + 2] = 0.5f * (-3 * f3 + 4 * f2 + f);
            wt[i * 4 + 3] = 0.5f * (f3 - f2);
        }
    }
    private static int clamp(int v) { return v < 0 ? 0 : Math.min(v, 255); }
}
