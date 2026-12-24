package com.thermalview.app;

import java.io.IOException;
import java.nio.*;
import java.nio.file.*;
import java.util.Random;

/** Writes reference results that the Windows version is compared with. Usage: Vectors folder */
public class Vectors {
    static Path dir;
    static void ints(String n, int[] v) throws IOException { ByteBuffer b = ByteBuffer.allocate(v.length * 4).order(ByteOrder.LITTLE_ENDIAN); b.asIntBuffer().put(v); Files.write(dir.resolve(n), b.array()); }
    static void floats(String n, float... v) throws IOException { ByteBuffer b = ByteBuffer.allocate(v.length * 4).order(ByteOrder.LITTLE_ENDIAN); b.asFloatBuffer().put(v); Files.write(dir.resolve(n), b.array()); }
    public static void main(String[] a) throws IOException {
        dir = Files.createDirectories(Path.of(a[0]));
        int[] raw = Check.scene(160, 120);
        ints("raw.bin", raw);
        Files.write(dir.resolve("frame.bin"), Check.frame(raw, 160, 120, "{\"shutterState\":\"ON\"}"));
        ThermalMath m = new ThermalMath(0.95, 0);
        float[] t = new float[raw.length];
        for (int i = 0; i < t.length; i++) t[i] = m.celsius(raw[i]);
        floats("temps.bin", t);
        for (int n = 0; n < Palettes.NAMES.length; n++) { Renderer r = new Renderer(); r.render(t, 160, 120, Palettes.table(n), null); ints("pixels" + n + ".bin", r.pixels); }
        for (int k = 0; k < 8; k++) {
            Random r = new Random(500 + k);
            double[][] o = AlignCheck.objs(r, 14);
            float[] heat = AlignCheck.heat(o, r, 0.08);
            int[] light = AlignCheck.light(k % 4 == 3 ? AlignCheck.objs(r, 14) : o, r, 0.03, -0.02, 1.1);
            Aligner al = new Aligner();
            al.load(heat, 160, 120, light, 320, 240);
            float[] out = new float[11];
            out[0] = 0.01f; out[1] = 0; out[2] = 1.1f;
            out[3] = al.track(out[0], out[1], out[2]) ? 1 : 0; out[4] = al.x; out[5] = al.y; out[6] = al.zoom;
            out[7] = al.fit() ? 1 : 0; out[8] = al.x; out[9] = al.y; out[10] = al.zoom;
            floats("align" + k + "_t.bin", heat); ints("align" + k + "_l.bin", light); floats("align" + k + "_r.bin", out);
        }
    }
}
