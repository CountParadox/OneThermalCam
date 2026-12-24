// Usage: Checks.exe camera (reports on the connected camera), Checks.exe webcam <png> (saves what the virtual webcam shows), or
//        Checks.exe <folder with vectors written by the Java checks> <folder for pictures>
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace ThermalView
{
    static class Checks
    {
        static int failures;
        static void Ok(bool b, string s) { Console.WriteLine((b ? "PASS " : "FAIL ") + s); if (!b) failures++; }
        static int[] Ints(string f) { byte[] b = File.ReadAllBytes(f); int[] r = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, r, 0, b.Length); return r; }
        static float[] Floats(string f) { byte[] b = File.ReadAllBytes(f); float[] r = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, r, 0, b.Length); return r; }
        static Button Find(MainForm f, string name) { return (Button)typeof(MainForm).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(f); }
        static void Pump(int ms) { DateTime end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(5); } }

        [STAThread]
        static int Main(string[] a)
        {
            if (a.Length == 1 && a[0] == "camera")
            {
                int n = 0;
                UsbCamera c = new UsbCamera(f => n++, (st, text) => Console.WriteLine(st + ": " + text));
                Thread.Sleep(12000);
                Console.WriteLine(n + " frames\n" + c.Report()); c.Dispose(); return 0;
            }
            if (a.Length == 2 && a[0] == "webcam") return WebcamReader.Run(a[1], 3000);
            string v = a[0], o = a[1];
            byte[] frame = File.ReadAllBytes(Path.Combine(v, "frame.bin"));
            int[] raw = Ints(Path.Combine(v, "raw.bin"));
            foreach (int chunk in new[] { 131072, 16384, 512, 1 })
            {
                List<Frame> got = new List<Frame>();
                FrameParser p = new FrameParser(got.Add);
                for (int n = 0; n < 2; n++) for (int i = 0; i < frame.Length; i += chunk)
                { byte[] c = new byte[Math.Min(chunk, frame.Length - i)]; Buffer.BlockCopy(frame, i, c, 0, c.Length); p.Feed(c, c.Length); }
                Ok(got.Count == 2 && Same(got[1].Raw, raw) && got[0].Jpeg.Length == 5000 && !got[0].Calibrating, "decodes frames in chunks of " + chunk);
            }
            { List<Frame> got = new List<Frame>(); FrameParser p = new FrameParser(got.Add); byte[] cut = (byte[])frame.Clone(); p.Feed(cut, 20000); p.Feed(frame, frame.Length); Ok(got.Count == 1 && Same(got[0].Raw, raw), "recovers after a cut-off frame"); }
            ThermalMath m = new ThermalMath(0.95, 0);
            float[] t = Array.ConvertAll(raw, m.Celsius), jt = Floats(Path.Combine(v, "temps.bin"));
            float worst = 0; for (int i = 0; i < t.Length; i++) worst = Math.Max(worst, Math.Abs(t[i] - jt[i]));
            Ok(worst < 0.001f, "temperatures match Android (largest difference " + worst + ")");
            for (int n = 0; n < Palettes.Names.Length; n++)
            {
                Renderer r = new Renderer(); r.Render(jt, 160, 120, Palettes.Table(n), null);
                int[] want = Ints(Path.Combine(v, "pixels" + n + ".bin")); int diff = 0;
                for (int i = 0; i < want.Length; i++) for (int s = 0; s < 24; s += 8) diff = Math.Max(diff, Math.Abs((want[i] >> s & 255) - (r.Pixels[i] >> s & 255)));
                if (diff > 1) Ok(false, Palettes.Names[n] + " picture differs by " + diff);
            }
            Ok(true, "compared all palettes with Android");
            int agreed = 0, cases = 0;
            for (int k = 0; File.Exists(Path.Combine(v, "align" + k + "_t.bin")); k++, cases++)
            {
                float[] want = Floats(Path.Combine(v, "align" + k + "_r.bin"));
                Aligner al = new Aligner();
                al.Load(Floats(Path.Combine(v, "align" + k + "_t.bin")), 160, 120, Ints(Path.Combine(v, "align" + k + "_l.bin")), 320, 240);
                bool tr = al.Track(want[0], want[1], want[2]); bool same = tr == (want[3] != 0) && (!tr || Near(al, want, 4));
                bool fi = al.Fit(); same &= fi == (want[7] != 0) && (!fi || Near(al, want, 8));
                if (same) agreed++;
            }
            Ok(cases > 0 && agreed == cases, "alignment matches Android in " + agreed + " of " + cases + " scenes");

            {
                int[] rgb = { 0xFFFFFF, 0x000000, 0xFF0000, 0x0000FF }, want = { 235, 128, 128, 16, 128, 128, 82, 90, 240, 41, 240, 110 }; bool ok = true;
                for (int i = 0; i < 4; i++)
                {
                    byte[] px = new byte[16]; for (int j = 0; j < 16; j++) px[j] = (byte)(rgb[i] >> 8 * (j % 4));
                    byte[] n = Webcam.ToNv12(px, 2, 2); ok &= n[0] == want[3 * i] && n[3] == want[3 * i] && n[4] == want[3 * i + 1] && n[5] == want[3 * i + 2];
                }
                Ok(ok, "webcam colours follow BT.601");
            }
            // The real window, driven by demo frames with a made-up ordinary-camera photo. Settings are neither read nor saved.
            Application.EnableVisualStyles();
            using (MainForm f = new MainForm(false))
            {
                f.Show(); f.StartDemo(); Pump(2500); Shot(f, Path.Combine(o, "window.png"));
                ThermalPicture pic = (ThermalPicture)typeof(MainForm).GetField("view", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(f);
                Ok(pic.HasPicture, "window shows the demo picture");
                using (Bitmap b = pic.Snapshot(pic.PhotoSize)) b.Save(Path.Combine(o, "photo.png"));
                string avi = Path.Combine(o, "video.avi"); if (File.Exists(avi)) File.Delete(avi);
                using (AviWriter w = new AviWriter(avi, pic.VideoSize.Width, pic.VideoSize.Height))
                    for (int i = 0; i < 25; i++) { using (Bitmap b = pic.Snapshot(w.Size)) w.Add(b); Pump(110); }
                foreach (string n in new[] { "osd", "lockRange", "detailButton" }) Find(f, n).PerformClick();
                ((ListBox)typeof(MainForm).GetField("paletteList", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(f)).SelectedIndex = 4;
                Find(f, "freeze").PerformClick(); Pump(600); Shot(f, Path.Combine(o, "window_osd_off.png"));
                Ok(pic.PhotoSize == new Size(1080, 1440), "clean photos are the plain picture shape");
                f.Close();
            }
            Console.WriteLine(failures + " failures");
            return failures;
        }
        static bool Near(Aligner a, float[] w, int i) { return Math.Abs(a.X - w[i]) < 0.001 && Math.Abs(a.Y - w[i + 1]) < 0.001 && Math.Abs(a.Zoom - w[i + 2]) < 0.001; }
        static bool Same(int[] a, int[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
        static void Shot(Form f, string path) { using (Bitmap b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(Point.Empty, f.Size)); b.Save(path, ImageFormat.Png); } }
    }
}
