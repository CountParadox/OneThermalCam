package com.thermalview.app;

/**
 * Converts sensor counts to Celsius. The Planck constants are published values from another
 * FLIR One, not read from this camera, so treat results as estimates and use the offset.
 */
public final class ThermalMath {
    private static final double R1 = 16528.178, B = 1427.5, F = 1.0, O = -1307.0, R2 = 0.012258549;
    private static final double REFLECTED_C = 20.0;
    private final float[] lut = new float[65536];

    public ThermalMath(double emissivity, double offset) {
        double refl = R1 / (R2 * (Math.exp(B / (REFLECTED_C + 273.15)) - F)) - O;
        for (int i = 0; i < lut.length; i++) {
            double obj = (i * 4.0 - (1 - emissivity) * refl) / emissivity + O;
            double t = obj <= 1 ? -60 : B / Math.log(R1 / (R2 * obj) + F) - 273.15;
            lut[i] = (float) (Math.max(-60, Math.min(600, t)) + offset);
        }
    }
    public float celsius(int raw) { return lut[raw & 0xFFFF]; }
}
