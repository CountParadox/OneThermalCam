package com.thermalview.app;

import java.util.Arrays;

/**
 * Lines the ordinary camera up with the thermal one by matching the direction of edges.
 * Hot/cold and light/dark need not agree: only where edges are and which way they run.
 * Shifts are fractions of the picture size. No Android classes, so it can be tested on a PC.
 */
public final class Aligner {
    static final int W = 160, H = 120, POINTS = 2500;
    private final float[] tc = new float[W * H], ts = new float[W * H], vc = new float[W * H], vs = new float[W * H];
    private final float[] mag = new float[W * H];
    private final int[] points = new int[POINTS];
    private final int[] cols = new int[W], rows = new int[H];
    private int count;
    static final float TRACK_SURE = 3.5f, FIT_SURE = 6.5f;
    public float x, y, zoom, confidence; // result of the last successful search

    /** Returns false if the thermal picture is not 160x120 or has too few edges to go by. */
    public boolean load(float[] t, int w, int h, int[] lum, int lw, int lh) {
        if (w != W || h != H || lum == null || lw < W || lh < H) return false;
        edges(blur(t), tc, ts);
        for (int i = 0; i < mag.length; i++) mag[i] = (float) Math.hypot(tc[i], ts[i]);
        float[] order = mag.clone();
        Arrays.sort(order);
        float cut = Math.max(0.3f, order[order.length - POINTS]);
        count = 0;
        for (int i = 0; i < mag.length && count < POINTS; i++) if (mag[i] >= cut) points[count++] = i;
        float[] v = new float[W * H];
        for (int j = 0; j < H; j++) for (int i = 0; i < W; i++) {
            int x0 = i * lw / W, x1 = (i + 1) * lw / W, y0 = j * lh / H, y1 = (j + 1) * lh / H, sum = 0;
            for (int b = y0; b < y1; b++) for (int a = x0; a < x1; a++) sum += lum[b * lw + a];
            v[j * W + i] = sum / (float) ((x1 - x0) * (y1 - y0));
        }
        edges(blur(v), vc, vs);
        return count >= 250;
    }

    /** Small search around a known alignment, for following changes in distance. */
    public boolean track(float bx, float by, float z) {
        return search(bx, by, z, z, 1, 12, 1, 1, TRACK_SURE);
    }
    /** Wide search, including zoom. */
    public boolean fit() {
        if (!search(0, 0, 0.7f, 1.5f, 0.04f, 26, 2, 3, FIT_SURE)) return false;
        float cx = x, cy = y, cz = zoom;
        float sure = confidence;
        boolean ok = search(cx, cy, cz - 0.04f, cz + 0.04f, 0.01f, 3, 1, 1, 0);
        confidence = sure;
        return ok;
    }

    private boolean search(float bx, float by, float z0, float z1, float dz, int radius, int step, int stride, float sure) {
        int n = 2 * (radius / step) + 1, bi = 0, bj = 0;
        float best = -1, bestZoom = z0;
        float[] s = new float[n * n], keep = null;
        double sum = 0, sq = 0; int total = 0;
        for (float z = z0; z <= z1 + 1e-4f; z += dz) {
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) {
                float v = score(bx * W + (i - n / 2) * step, by * H + (j - n / 2) * step, z, stride);
                s[j * n + i] = v; sum += v; sq += v * v; total++;
                if (v > best) { best = v; bi = i; bj = j; bestZoom = z; keep = null; }
            }
            if (keep == null) keep = s.clone();
        }
        double mean = sum / total, sd = Math.sqrt(Math.max(1e-9, sq / total - mean * mean));
        confidence = (float) ((best - mean) / sd);
        boolean edge = bi == 0 || bj == 0 || bi == n - 1 || bj == n - 1;
        // A tiny refinement window has no background to compare with, so it passes sure = 0.
        if (best < 0.10f || edge || confidence < sure) return false;
        float px = peak(keep[bj * n + bi - 1], best, keep[bj * n + bi + 1]);
        float py = peak(keep[(bj - 1) * n + bi], best, keep[(bj + 1) * n + bi]);
        x = bx + (bi - n / 2 + px) * step / W;
        y = by + (bj - n / 2 + py) * step / H;
        zoom = bestZoom;
        return true;
    }

    private float score(float sx, float sy, float z, int stride) {
        // Work out each column and row once per position rather than once per point.
        for (int i = 0; i < W; i++) {
            int v = (int) Math.floor((i + 0.5f - W / 2f - sx) / z + W / 2f);
            cols[i] = v < 0 || v >= W ? -1 : v;
        }
        for (int i = 0; i < H; i++) {
            int v = (int) Math.floor((i + 0.5f - H / 2f - sy) / z + H / 2f);
            rows[i] = v < 0 || v >= H ? -1 : v * W;
        }
        float sum = 0; int used = 0;
        for (int k = 0; k < count; k += stride) {
            int p = points[k], c = cols[p % W], r = rows[p / W];
            if (c < 0 || r < 0) continue;
            sum += tc[p] * vc[r + c] + ts[p] * vs[r + c];
            used++;
        }
        return used < count / stride * 0.6f ? 0 : sum / used;
    }
    private static float peak(float a, float b, float c) {
        float d = a - 2 * b + c;
        return d > -1e-6f ? 0 : Math.max(-0.5f, Math.min(0.5f, 0.5f * (a - c) / d));
    }

    /** Edge direction as a doubled angle, so opposite-facing edges count as the same; weak edges fade to 0. */
    private static void edges(float[] a, float[] c, float[] s) {
        float[] g = new float[W * H];
        Arrays.fill(c, 0); Arrays.fill(s, 0);
        for (int y = 2; y < H - 2; y++) for (int x = 2; x < W - 2; x++) {
            int i = y * W + x;
            float gx = a[i + 1] - a[i - 1], gy = a[i + W] - a[i - W];
            c[i] = gx * gx - gy * gy; s[i] = 2 * gx * gy; g[i] = gx * gx + gy * gy;
        }
        float[] o = g.clone();
        Arrays.sort(o);
        float eps = Math.max(1e-6f, o[(int) (o.length * 0.85)]);
        for (int i = 0; i < g.length; i++) { c[i] /= g[i] + eps; s[i] /= g[i] + eps; }
    }
    private static float[] blur(float[] a) {
        for (int pass = 0; pass < 2; pass++) {
            float[] b = a.clone();
            for (int y = 1; y < H - 1; y++) for (int x = 1; x < W - 1; x++) {
                int i = y * W + x;
                b[i] = (4 * a[i] + 2 * (a[i - 1] + a[i + 1] + a[i - W] + a[i + W])
                        + a[i - W - 1] + a[i - W + 1] + a[i + W - 1] + a[i + W + 1]) / 16;
            }
            a = b;
        }
        return a;
    }
}
