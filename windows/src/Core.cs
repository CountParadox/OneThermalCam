// Decoder, temperature maths, palettes, picture and alignment. A direct port of the Android classes of the same names.
using System;
using System.Collections.Generic;
using System.Text;

namespace ThermalView
{
    public sealed class Frame
    {
        public int Width, Height;
        public int[] Raw;
        public byte[] Jpeg;
        public string Status;
        public bool Calibrating;
    }

    /// <summary>
    /// Reassembles camera frames from USB chunks. Little-endian 28-byte header:
    /// 0 magic EF BE 00 00, 8 payload size, 12 thermal size, 16 JPEG size, 20 status size.
    /// Thermal data is a run of 164-byte packets: 4 bytes of packet header, then 80 16-bit pixels.
    /// </summary>
    public sealed class FrameParser
    {
        const int Header = 28, Packet = 164, PacketPixels = 80, Max = 4 << 20;
        byte[] buf = new byte[1 << 20];
        int len;
        readonly Action<Frame> onFrame;
        public volatile string LastSizes = "none";
        public volatile int Rejected;

        public FrameParser(Action<Frame> listener) { onFrame = listener; }
        public void Reset() { len = 0; }

        public void Feed(byte[] d, int n)
        {
            if (IsMagic(d, 0, n) && len > 0) { Rejected++; len = 0; } // previous frame was cut short
            if (len + n > Max) { Rejected++; len = 0; }
            if (n > Max) return;
            if (len + n > buf.Length) Array.Resize(ref buf, Math.Max(len + n, buf.Length * 2));
            Buffer.BlockCopy(d, 0, buf, len, n);
            len += n;
            while (true)
            {
                int s = 0;
                while (s < len && !IsMagic(buf, s, len) && !(len - s < 4 && Prefix(s))) s++;
                if (s > 0) Drop(s);
                if (len < Header) return;
                long payload = U32(8), th = U32(12), jp = U32(16), st = U32(20);
                if (payload > Max - Header || th + jp + st > payload) { Rejected++; Drop(4); continue; }
                int total = Header + (int)payload;
                if (len < total) return;
                Frame f = Decode((int)th, (int)jp, (int)st);
                Drop(total);
                if (f != null) onFrame(f); else Rejected++;
            }
        }

        Frame Decode(int th, int jp, int st)
        {
            LastSizes = "thermal " + th + ", photo " + jp + ", status " + st;
            Frame f = new Frame();
            int perRow;
            if (th >= 240 * Packet) { f.Width = 160; f.Height = 120; perRow = 2; }
            else if (th >= 60 * Packet) { f.Width = 80; f.Height = 60; perRow = 1; }
            else return null;
            f.Raw = new int[f.Width * f.Height];
            int o = 0;
            for (int p = 0; p < f.Height * perRow; p++)
            {
                int b = Header + p * Packet + 4;
                for (int i = 0; i < PacketPixels; i++, b += 2) f.Raw[o++] = buf[b] | buf[b + 1] << 8;
            }
            int j = Header + th;
            f.Jpeg = new byte[jp];
            Buffer.BlockCopy(buf, j, f.Jpeg, 0, jp);
            f.Status = Encoding.UTF8.GetString(buf, j + jp, st).Trim();
            f.Calibrating = f.Status.Contains("\"FFC\"");
            return f;
        }

        void Drop(int n) { Buffer.BlockCopy(buf, n, buf, 0, len - n); len -= n; }
        bool Prefix(int s)
        {
            return buf[s] == 0xEF && (len - s < 2 || buf[s + 1] == 0xBE) && (len - s < 3 || buf[s + 2] == 0);
        }
        long U32(int o) { return BitConverter.ToUInt32(buf, o); }
        static bool IsMagic(byte[] b, int o, int n)
        {
            return n - o >= 4 && b[o] == 0xEF && b[o + 1] == 0xBE && b[o + 2] == 0 && b[o + 3] == 0;
        }
    }

    /// <summary>
    /// Converts sensor counts to Celsius. The Planck constants are published values from another
    /// FLIR One, not read from this camera, so treat results as estimates and use the offset.
    /// </summary>
    public sealed class ThermalMath
    {
        const double R1 = 16528.178, B = 1427.5, F = 1.0, O = -1307.0, R2 = 0.012258549, ReflectedC = 20.0;
        readonly float[] lut = new float[65536];

        public ThermalMath(double emissivity, double offset)
        {
            double refl = R1 / (R2 * (Math.Exp(B / (ReflectedC + 273.15)) - F)) - O;
            for (int i = 0; i < lut.Length; i++)
            {
                double obj = (i * 4.0 - (1 - emissivity) * refl) / emissivity + O;
                double t = obj <= 1 ? -60 : B / Math.Log(R1 / (R2 * obj) + F) - 273.15;
                lut[i] = (float)(Math.Max(-60, Math.Min(600, t)) + offset);
            }
        }
        public float Celsius(int raw) { return lut[raw & 0xFFFF]; }
    }

    public static class Palettes
    {
        public static readonly string[] Names = { "Iron", "Rainbow", "Inferno", "Lava", "Arctic", "White hot", "Black hot",
            "Turbo", "Viridis", "Glow", "Red alert", "Night", "Candy", "Contrast" };
        static readonly int[][] Stops = {
            new[]{0x00000A, 0x1E0070, 0x7A0099, 0xC8286E, 0xF06A14, 0xFFB400, 0xFFF08C, 0xFFFFFF},
            new[]{0x00004B, 0x0032DC, 0x00B4E6, 0x00C850, 0xC8E600, 0xFFAA00, 0xF01E00, 0xFFE6E6},
            new[]{0x000004, 0x280B54, 0x65156E, 0x9F2A63, 0xD44842, 0xF57D15, 0xFAC127, 0xFCFFA4},
            new[]{0x000000, 0x2B0A3D, 0x781414, 0xD2280A, 0xFF7800, 0xFFDC32, 0xFFFFFF},
            new[]{0x05103C, 0x0046C8, 0x32BEFF, 0xC8D2DC, 0xC88C46, 0xFFAA1E, 0xFFF08C},
            new[]{0x000000, 0xFFFFFF},
            new[]{0xFFFFFF, 0x000000},
            new[]{0x30123B, 0x4662D7, 0x36AAF9, 0x1AE4B6, 0x72FE5E, 0xC8EF34, 0xFABA39, 0xF66B19, 0xCB2A04, 0x7A0403},
            new[]{0x440154, 0x46327E, 0x365C8D, 0x277F8E, 0x1FA187, 0x4AC16D, 0xA0DA39, 0xFDE725},
            new[]{0x000000, 0x5A0000, 0xC80000, 0xFF6400, 0xFFC800, 0xFFFFC8},
            new[]{0x000000, 0x3C3C3C, 0x787878, 0xB4B4B4, 0xE6E6E6, 0xFF2800, 0xFFB400},
            new[]{0x000800, 0x003C0A, 0x00961E, 0x3CF050, 0xDCFFDC},
            new[]{0x140032, 0x5A14B4, 0xDC32C8, 0xFF78A0, 0xFFC8B4, 0xFFFFF0},
            new[]{0x000000, 0x0000FF, 0x00FFFF, 0x00FF00, 0xFFFF00, 0xFF0000, 0xFF00FF, 0xFFFFFF},
        };
        static readonly int[][] tables = Build();

        public static int[] Table(int index) { return tables[index]; }
        static int[][] Build()
        {
            int[][] all = new int[Stops.Length][];
            for (int n = 0; n < all.Length; n++)
            {
                int[] s = Stops[n], t = new int[256];
                for (int i = 0; i < 256; i++)
                {
                    float p = i / 255f * (s.Length - 1);
                    int k = Math.Min((int)p, s.Length - 2);
                    float f = p - k;
                    int c = 0xFF;
                    for (int sh = 16; sh >= 0; sh -= 8)
                    {
                        int a = s[k] >> sh & 255, b = s[k + 1] >> sh & 255;
                        c = c << 8 | (int)Math.Floor(a + (b - a) * f + 0.5f);
                    }
                    t[i] = c;
                }
                all[n] = t;
            }
            return all;
        }
    }

    /// <summary>Turns temperatures into a smooth 640x480 picture.</summary>
    public sealed class Renderer
    {
        public const int W = 640, H = 480;
        public readonly int[] Pixels = new int[W * H];
        public float Lo = 20, Hi = 30; // displayed range
        public bool Locked;
        public int HotIndex, ColdIndex;
        bool haveRange;
        float[] sorted = new float[0], rows = new float[0];

        /// <param name="detail">Optional W*H brightness offsets from the ordinary camera.</param>
        public void Render(float[] t, int w, int h, int[] palette, float[] detail)
        {
            Measure(t);
            if (rows.Length != W * h) rows = new float[W * h];
            int[] ix = new int[W * 4], iy = new int[H * 4];
            float[] wx = new float[W * 4], wy = new float[H * 4];
            Weights(W, w, ix, wx); Weights(H, h, iy, wy);
            for (int y = 0; y < h; y++)
                for (int x = 0, k = 0; x < W; x++, k += 4)
                    rows[y * W + x] = t[y * w + ix[k]] * wx[k] + t[y * w + ix[k + 1]] * wx[k + 1]
                            + t[y * w + ix[k + 2]] * wx[k + 2] + t[y * w + ix[k + 3]] * wx[k + 3];
            float scale = 255f / Math.Max(0.1f, Hi - Lo);
            for (int y = 0; y < H; y++)
            {
                int k = y * 4, a = iy[k] * W, b = iy[k + 1] * W, c = iy[k + 2] * W, d = iy[k + 3] * W;
                for (int x = 0; x < W; x++)
                {
                    float v = rows[a + x] * wy[k] + rows[b + x] * wy[k + 1] + rows[c + x] * wy[k + 2] + rows[d + x] * wy[k + 3];
                    int i = (int)((v - Lo) * scale);
                    int p = palette[i < 0 ? 0 : Math.Min(i, 255)];
                    if (detail != null)
                    {
                        int e = (int)detail[y * W + x];
                        p = unchecked((int)0xFF000000) | Clamp((p >> 16 & 255) + e) << 16 | Clamp((p >> 8 & 255) + e) << 8 | Clamp((p & 255) + e);
                    }
                    Pixels[y * W + x] = p;
                }
            }
        }

        void Measure(float[] t)
        {
            HotIndex = ColdIndex = 0;
            for (int i = 1; i < t.Length; i++)
            {
                if (t[i] > t[HotIndex]) HotIndex = i;
                if (t[i] < t[ColdIndex]) ColdIndex = i;
            }
            if (Locked) return;
            if (sorted.Length != t.Length) sorted = new float[t.Length];
            Array.Copy(t, sorted, t.Length);
            Array.Sort(sorted);
            float a = sorted[t.Length / 200], b = sorted[t.Length - 1 - t.Length / 1000];
            if (b - a < 3) { float m = (a + b) / 2; a = m - 1.5f; b = m + 1.5f; } // don't amplify noise
            float k = haveRange && Math.Abs(a - Lo) + Math.Abs(b - Hi) < 20 ? 0.35f : 1f;
            Lo += (a - Lo) * k; Hi += (b - Hi) * k;
            haveRange = true;
        }

        static void Weights(int outSize, int inSize, int[] idx, float[] wt)
        {
            for (int i = 0; i < outSize; i++)
            {
                float s = (i + 0.5f) * inSize / outSize - 0.5f;
                int b = (int)Math.Floor(s);
                float f = s - b, f2 = f * f, f3 = f2 * f;
                for (int k = 0; k < 4; k++) idx[i * 4 + k] = Math.Max(0, Math.Min(inSize - 1, b - 1 + k));
                wt[i * 4] = 0.5f * (-f3 + 2 * f2 - f);
                wt[i * 4 + 1] = 0.5f * (3 * f3 - 5 * f2 + 2);
                wt[i * 4 + 2] = 0.5f * (-3 * f3 + 4 * f2 + f);
                wt[i * 4 + 3] = 0.5f * (f3 - f2);
            }
        }
        static int Clamp(int v) { return v < 0 ? 0 : Math.Min(v, 255); }
    }

    /// <summary>
    /// Lines the ordinary camera up with the thermal one by matching the direction of edges.
    /// Shifts are fractions of the picture size.
    /// </summary>
    public sealed class Aligner
    {
        const int W = 160, H = 120, Points = 2500;
        const float TrackSure = 3.5f, FitSure = 6.5f;
        readonly float[] tc = new float[W * H], ts = new float[W * H], vc = new float[W * H], vs = new float[W * H], mag = new float[W * H];
        readonly int[] points = new int[Points], cols = new int[W], rows = new int[H];
        int count;
        public float X, Y, Zoom, Confidence; // result of the last successful search

        /// <summary>False if the thermal picture is not 160x120 or has too few edges to go by.</summary>
        public bool Load(float[] t, int w, int h, int[] lum, int lw, int lh)
        {
            if (w != W || h != H || lum == null || lw < W || lh < H) return false;
            Edges(Blur(t), tc, ts);
            for (int i = 0; i < mag.Length; i++) mag[i] = (float)Math.Sqrt((double)tc[i] * tc[i] + (double)ts[i] * ts[i]);
            float[] order = (float[])mag.Clone();
            Array.Sort(order);
            float cut = Math.Max(0.3f, order[order.Length - Points]);
            count = 0;
            for (int i = 0; i < mag.Length && count < Points; i++) if (mag[i] >= cut) points[count++] = i;
            float[] v = new float[W * H];
            for (int j = 0; j < H; j++) for (int i = 0; i < W; i++)
            {
                int x0 = i * lw / W, x1 = (i + 1) * lw / W, y0 = j * lh / H, y1 = (j + 1) * lh / H, sum = 0;
                for (int b = y0; b < y1; b++) for (int a = x0; a < x1; a++) sum += lum[b * lw + a];
                v[j * W + i] = sum / (float)((x1 - x0) * (y1 - y0));
            }
            Edges(Blur(v), vc, vs);
            return count >= 250;
        }

        /// <summary>Small search around a known alignment, for following changes in distance.</summary>
        public bool Track(float bx, float by, float z) { return Search(bx, by, z, z, 1, 12, 1, 1, TrackSure); }

        /// <summary>Wide search, including zoom.</summary>
        public bool Fit()
        {
            if (!Search(0, 0, 0.7f, 1.5f, 0.04f, 26, 2, 3, FitSure)) return false;
            float cx = X, cy = Y, cz = Zoom, sure = Confidence;
            bool ok = Search(cx, cy, cz - 0.04f, cz + 0.04f, 0.01f, 3, 1, 1, 0);
            Confidence = sure;
            return ok;
        }

        bool Search(float bx, float by, float z0, float z1, float dz, int radius, int step, int stride, float sure)
        {
            int n = 2 * (radius / step) + 1, bi = 0, bj = 0, total = 0;
            float best = -1, bestZoom = z0;
            float[] s = new float[n * n], keep = null;
            double sum = 0, sq = 0;
            for (float z = z0; z <= z1 + 1e-4f; z += dz)
            {
                for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
                {
                    float v = Score(bx * W + (i - n / 2) * step, by * H + (j - n / 2) * step, z, stride);
                    s[j * n + i] = v; sum += v; sq += v * v; total++;
                    if (v > best) { best = v; bi = i; bj = j; bestZoom = z; keep = null; }
                }
                if (keep == null) keep = (float[])s.Clone();
            }
            double mean = sum / total, sd = Math.Sqrt(Math.Max(1e-9, sq / total - mean * mean));
            Confidence = (float)((best - mean) / sd);
            bool edge = bi == 0 || bj == 0 || bi == n - 1 || bj == n - 1;
            // A tiny refinement window has no background to compare with, so it passes sure = 0.
            if (best < 0.10f || edge || Confidence < sure) return false;
            float px = Peak(keep[bj * n + bi - 1], best, keep[bj * n + bi + 1]);
            float py = Peak(keep[(bj - 1) * n + bi], best, keep[(bj + 1) * n + bi]);
            X = bx + (bi - n / 2 + px) * step / W;
            Y = by + (bj - n / 2 + py) * step / H;
            Zoom = bestZoom;
            return true;
        }

        float Score(float sx, float sy, float z, int stride)
        {
            for (int i = 0; i < W; i++)
            {
                int v = (int)Math.Floor((i + 0.5f - W / 2f - sx) / z + W / 2f);
                cols[i] = v < 0 || v >= W ? -1 : v;
            }
            for (int i = 0; i < H; i++)
            {
                int v = (int)Math.Floor((i + 0.5f - H / 2f - sy) / z + H / 2f);
                rows[i] = v < 0 || v >= H ? -1 : v * W;
            }
            float sum = 0; int used = 0;
            for (int k = 0; k < count; k += stride)
            {
                int p = points[k], c = cols[p % W], r = rows[p / W];
                if (c < 0 || r < 0) continue;
                sum += tc[p] * vc[r + c] + ts[p] * vs[r + c];
                used++;
            }
            return used < count / stride * 0.6f ? 0 : sum / used;
        }
        static float Peak(float a, float b, float c)
        {
            float d = a - 2 * b + c;
            return d > -1e-6f ? 0 : Math.Max(-0.5f, Math.Min(0.5f, 0.5f * (a - c) / d));
        }

        /// <summary>Edge direction as a doubled angle, so opposite-facing edges count as the same; weak edges fade to 0.</summary>
        static void Edges(float[] a, float[] c, float[] s)
        {
            float[] g = new float[W * H];
            Array.Clear(c, 0, c.Length); Array.Clear(s, 0, s.Length);
            for (int y = 2; y < H - 2; y++) for (int x = 2; x < W - 2; x++)
            {
                int i = y * W + x;
                float gx = a[i + 1] - a[i - 1], gy = a[i + W] - a[i - W];
                c[i] = gx * gx - gy * gy; s[i] = 2 * gx * gy; g[i] = gx * gx + gy * gy;
            }
            float[] o = (float[])g.Clone();
            Array.Sort(o);
            float eps = Math.Max(1e-6f, o[(int)(o.Length * 0.85)]);
            for (int i = 0; i < g.Length; i++) { c[i] /= g[i] + eps; s[i] /= g[i] + eps; }
        }
        static float[] Blur(float[] a)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                float[] b = (float[])a.Clone();
                for (int y = 1; y < H - 1; y++) for (int x = 1; x < W - 1; x++)
                {
                    int i = y * W + x;
                    b[i] = (4 * a[i] + 2 * (a[i - 1] + a[i + 1] + a[i - W] + a[i + W])
                            + a[i - W - 1] + a[i - W + 1] + a[i + W - 1] + a[i + W + 1]) / 16;
                }
                a = b;
            }
            return a;
        }
    }
}
