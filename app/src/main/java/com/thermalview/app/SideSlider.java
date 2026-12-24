package com.thermalview.app;

import android.content.Context;
import android.graphics.*;
import android.view.MotionEvent;
import android.view.View;

/** Upright slider from -1 (bottom) to 1 (top). */
final class SideSlider extends View {
    interface Listener { void onSlide(float value, boolean finished); }
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final float u = getResources().getDisplayMetrics().density;
    Listener listener;
    private float value;
    SideSlider(Context c) { super(c); setContentDescription("Detail distance"); }
    void setValue(float v) { v = Math.max(-1, Math.min(1, v)); if (v != value) { value = v; invalidate(); } }
    float getValue() { return value; }

    @Override protected void onDraw(Canvas c) {
        float x = getWidth() / 2f, a = 22 * u, b = getHeight() - 22 * u, y = b - (value + 1) / 2 * (b - a);
        paint.setStrokeCap(Paint.Cap.ROUND);
        paint.setColor(0x90000000); paint.setStrokeWidth(10 * u); c.drawLine(x, a, x, b, paint);
        paint.setColor(0xD0FFFFFF); paint.setStrokeWidth(4 * u); c.drawLine(x, a, x, b, paint);
        paint.setColor(0xA0000000); c.drawCircle(x, y, 15 * u, paint);
        paint.setColor(0xFFFF9A3C); c.drawCircle(x, y, 13 * u, paint);
    }
    @Override public boolean onTouchEvent(MotionEvent e) {
        int act = e.getActionMasked();
        float a = 22 * u, b = getHeight() - 22 * u;
        setValue((b - e.getY()) / Math.max(1, b - a) * 2 - 1);
        if (listener != null) listener.onSlide(value, act == MotionEvent.ACTION_UP || act == MotionEvent.ACTION_CANCEL);
        return true;
    }
}
