package com.thermalview.app;

import android.content.Context;
import android.graphics.*;
import android.view.MotionEvent;
import android.view.View;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/** Shows the picture with spot readings, hot/cold markers and a temperature scale. */
final class ThermalView extends View {
    private final Bitmap bitmap = Bitmap.createBitmap(Renderer.W, Renderer.H, Bitmap.Config.ARGB_8888);
    private final Paint smooth = new Paint(Paint.FILTER_BITMAP_FLAG);
    private final Paint line = new Paint(Paint.ANTI_ALIAS_FLAG), text = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final List<float[]> spots = new ArrayList<>(); // x, y as fractions of the sensor
    private final Matrix matrix = new Matrix(), inverse = new Matrix();
    private float[] temps;
    private int tw, th, hot, cold;
    private int[] palette = Palettes.table(0);
    private float lo, hi;
    int rotation = 90; // chosen by the user
    int screenTurn;    // how far Android has turned the screen; undone so the picture stays put on the phone
    boolean osd = true; // readings, markers and scale; deliberately not remembered between sessions
    boolean fahrenheit, showExtremes = true, aligning;
    AlignListener alignListener;
    private float lastX, lastY, lastSpan;
    interface AlignListener { void onAlign(float dx, float dy, float zoom); }

    ThermalView(Context c) { super(c); spots.add(new float[]{0.5f, 0.5f}); }

    void show(Renderer r, float[] t, int w, int h, int[] pal) {
        bitmap.setPixels(r.pixels, 0, Renderer.W, 0, 0, Renderer.W, Renderer.H);
        temps = t; tw = w; th = h; hot = r.hotIndex; cold = r.coldIndex; lo = r.lo; hi = r.hi; palette = pal;
        invalidate();
    }
    boolean hasPicture() { return temps != null; }
    int turn() { return (rotation + screenTurn) % 360; }
    void drawScene(Canvas c, int w, int h) { draw(c, w, h, new Matrix()); }
    void clearSpots() { spots.clear(); spots.add(new float[]{0.5f, 0.5f}); invalidate(); }

    String format(float c) {
        return String.format(Locale.getDefault(), fahrenheit ? "%.1f\u00b0F" : "%.1f\u00b0C", fahrenheit ? c * 1.8f + 32 : c);
    }

    @Override protected void onDraw(Canvas c) { draw(c, getWidth(), getHeight(), matrix); }

    Bitmap snapshot() {
        boolean side = turn() % 180 != 0;
        Bitmap b = Bitmap.createBitmap(side ? 1080 : 1440, (side ? 1440 : 1080) + (osd ? 110 : 0), Bitmap.Config.ARGB_8888);
        Canvas c = new Canvas(b);
        c.drawColor(0xFF101014);
        draw(c, b.getWidth(), b.getHeight(), new Matrix());
        return b;
    }

    private void draw(Canvas c, int vw, int vh, Matrix m) {
        if (temps == null) return;
        float u = Math.min(vw, vh) / 360f, bar = osd ? 36 * u : 0;
        boolean side = turn() % 180 != 0;
        float iw = side ? Renderer.H : Renderer.W, ih = side ? Renderer.W : Renderer.H;
        float s = Math.min(vw / iw, (vh - bar) / ih);
        m.reset();
        m.postTranslate(-Renderer.W / 2f, -Renderer.H / 2f);
        m.postRotate(turn());
        m.postScale(s, s);
        m.postTranslate(vw / 2f, (vh - bar) / 2f);
        c.drawBitmap(bitmap, m, smooth);
        if (!osd) return;
        text.setTextSize(14 * u);
        text.setTypeface(Typeface.DEFAULT_BOLD);
        if (showExtremes) {
            marker(c, m, u, (hot % tw + 0.5f) / tw, (hot / tw + 0.5f) / th, 0xFFFF5040, temps[hot]);
            marker(c, m, u, (cold % tw + 0.5f) / tw, (cold / tw + 0.5f) / th, 0xFF50B4FF, temps[cold]);
        }
        for (float[] p : spots) marker(c, m, u, p[0], p[1], 0xFFFFFFFF, average(p));
        // temperature scale
        float y = vh - bar + 8 * u, x0 = 70 * u, x1 = vw - 70 * u;
        for (int i = 0; i < 256; i++) {
            line.setStyle(Paint.Style.FILL); line.setColor(palette[i]);
            c.drawRect(x0 + (x1 - x0) * i / 256, y, x0 + (x1 - x0) * (i + 1) / 256 + 1, y + 16 * u, line);
        }
        text.setTextAlign(Paint.Align.RIGHT); label(c, format(lo), x0 - 6 * u, y + 13 * u, 0xFFFFFFFF, u);
        text.setTextAlign(Paint.Align.LEFT); label(c, format(hi), x1 + 6 * u, y + 13 * u, 0xFFFFFFFF, u);
    }

    private float average(float[] p) {
        int cx = Math.min(tw - 1, (int) (p[0] * tw)), cy = Math.min(th - 1, (int) (p[1] * th)), n = 0;
        float sum = 0;
        for (int y = Math.max(0, cy - 1); y <= Math.min(th - 1, cy + 1); y++)
            for (int x = Math.max(0, cx - 1); x <= Math.min(tw - 1, cx + 1); x++, n++) sum += temps[y * tw + x];
        return sum / n;
    }

    private void marker(Canvas c, Matrix m, float u, float fx, float fy, int color, float temp) {
        float[] p = {fx * Renderer.W, fy * Renderer.H};
        m.mapPoints(p);
        line.setStyle(Paint.Style.STROKE);
        for (int pass = 0; pass < 2; pass++) {
            line.setStrokeWidth((pass == 0 ? 4 : 2) * u);
            line.setColor(pass == 0 ? 0xA0000000 : color);
            c.drawLine(p[0] - 9 * u, p[1], p[0] + 9 * u, p[1], line);
            c.drawLine(p[0], p[1] - 9 * u, p[0], p[1] + 9 * u, line);
        }
        boolean left = p[0] > c.getWidth() - 80 * u;
        text.setTextAlign(left ? Paint.Align.RIGHT : Paint.Align.LEFT);
        label(c, format(temp), p[0] + (left ? -11 : 11) * u, Math.max(16 * u, p[1] - 5 * u), color, u);
    }
    private void label(Canvas c, String s, float x, float y, int color, float u) {
        text.setStyle(Paint.Style.STROKE); text.setStrokeWidth(3 * u); text.setColor(0xC0000000); c.drawText(s, x, y, text);
        text.setStyle(Paint.Style.FILL); text.setColor(color); c.drawText(s, x, y, text);
    }

    @Override public boolean onTouchEvent(MotionEvent e) {
        if (temps == null || !matrix.invert(inverse)) return false;
        float[] p = {e.getX(), e.getY()};
        inverse.mapPoints(p);
        float x = p[0] / Renderer.W, y = p[1] / Renderer.H;
        if (aligning) {
            float span = e.getPointerCount() > 1 ? (float) Math.hypot(e.getX(0) - e.getX(1), e.getY(0) - e.getY(1)) : 0;
            if (e.getActionMasked() == MotionEvent.ACTION_MOVE && alignListener != null) {
                if (span > 0 && lastSpan > 0) alignListener.onAlign(0, 0, span / lastSpan);
                else if (span == 0 && lastSpan == 0) alignListener.onAlign(x - lastX, y - lastY, 1);
            }
            lastX = x; lastY = y; lastSpan = span;
            return true;
        }
        if (osd && e.getActionMasked() == MotionEvent.ACTION_UP && x >= 0 && x < 1 && y >= 0 && y < 1) {
            for (float[] q : spots)
                if (Math.hypot(q[0] - x, (q[1] - y) * 0.75) < 0.05) { spots.remove(q); invalidate(); return true; }
            if (spots.size() >= 6) spots.remove(0);
            spots.add(new float[]{x, y});
            invalidate();
        }
        return true;
    }
}
