package com.thermalview.app;

/** Decides whether the screen must be turned upside down to look upright. No Android classes. */
final class Flip {
    /**
     * tilt: degrees the phone is turned clockwise from its normal upright position, or -1 if lying flat.
     * screen: quarter turns Android has already applied. Between positions the current answer is kept.
     */
    static boolean decide(int tilt, int screen, boolean now) {
        if (tilt < 0) return now;
        int off = (tilt + 90 * screen) % 360;
        if (off > 135 && off < 225) return true;
        if (off < 45 || off > 315) return false;
        return now;
    }
    private Flip() {}
}
