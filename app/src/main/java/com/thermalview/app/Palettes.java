package com.thermalview.app;

public final class Palettes {
    public static final String[] NAMES = {"Iron", "Rainbow", "Inferno", "Lava", "Arctic", "White hot", "Black hot",
        "Turbo", "Viridis", "Glow", "Red alert", "Night", "Candy", "Contrast"};
    private static final int[][] STOPS = {
        {0x00000A, 0x1E0070, 0x7A0099, 0xC8286E, 0xF06A14, 0xFFB400, 0xFFF08C, 0xFFFFFF},
        {0x00004B, 0x0032DC, 0x00B4E6, 0x00C850, 0xC8E600, 0xFFAA00, 0xF01E00, 0xFFE6E6},
        {0x000004, 0x280B54, 0x65156E, 0x9F2A63, 0xD44842, 0xF57D15, 0xFAC127, 0xFCFFA4},
        {0x000000, 0x2B0A3D, 0x781414, 0xD2280A, 0xFF7800, 0xFFDC32, 0xFFFFFF},
        {0x05103C, 0x0046C8, 0x32BEFF, 0xC8D2DC, 0xC88C46, 0xFFAA1E, 0xFFF08C},
        {0x000000, 0xFFFFFF},
        {0xFFFFFF, 0x000000},
        {0x30123B, 0x4662D7, 0x36AAF9, 0x1AE4B6, 0x72FE5E, 0xC8EF34, 0xFABA39, 0xF66B19, 0xCB2A04, 0x7A0403},
        {0x440154, 0x46327E, 0x365C8D, 0x277F8E, 0x1FA187, 0x4AC16D, 0xA0DA39, 0xFDE725},
        {0x000000, 0x5A0000, 0xC80000, 0xFF6400, 0xFFC800, 0xFFFFC8},
        {0x000000, 0x3C3C3C, 0x787878, 0xB4B4B4, 0xE6E6E6, 0xFF2800, 0xFFB400},
        {0x000800, 0x003C0A, 0x00961E, 0x3CF050, 0xDCFFDC},
        {0x140032, 0x5A14B4, 0xDC32C8, 0xFF78A0, 0xFFC8B4, 0xFFFFF0},
        {0x000000, 0x0000FF, 0x00FFFF, 0x00FF00, 0xFFFF00, 0xFF0000, 0xFF00FF, 0xFFFFFF},
    };
    private static final int[][] TABLES = new int[STOPS.length][];

    public static synchronized int[] table(int index) {
        if (TABLES[index] == null) {
            int[] s = STOPS[index], t = new int[256];
            for (int i = 0; i < 256; i++) {
                float p = i / 255f * (s.length - 1);
                int k = Math.min((int) p, s.length - 2);
                float f = p - k;
                int c = 0xFF;
                for (int sh = 16; sh >= 0; sh -= 8) {
                    int a = s[k] >> sh & 255, b = s[k + 1] >> sh & 255;
                    c = c << 8 | Math.round(a + (b - a) * f);
                }
                t[i] = c;
            }
            TABLES[index] = t;
        }
        return TABLES[index];
    }
    private Palettes() {}
}
