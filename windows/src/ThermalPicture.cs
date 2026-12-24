using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ThermalView
{
    /// <summary>Shows the picture with spot readings, hot/cold markers and a temperature scale.</summary>
    public sealed class ThermalPicture : Control
    {
        readonly Bitmap bitmap = new Bitmap(Renderer.W, Renderer.H, PixelFormat.Format32bppRgb);
        readonly List<PointF> spots = new List<PointF> { new PointF(0.5f, 0.5f) }; // fractions of the sensor
        float[] temps;
        int tw, th, hot, cold;
        int[] palette = Palettes.Table(0);
        float lo, hi;
        Matrix shown = new Matrix();
        PointF last;
        bool dragging;
        public int Turn = 90;
        public bool Fahrenheit, ShowExtremes = true, Aligning;
        public bool Osd = true; // readings, markers and scale; deliberately not remembered between sessions
        public event Action<float, float, float> Align; // dx, dy, zoom
        static readonly Color Back = Color.FromArgb(16, 16, 20);

        public ThermalPicture()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Back;
            AccessibleName = "Thermal picture";
        }
        public bool HasPicture { get { return temps != null; } }
        bool Side { get { return Turn % 180 != 0; } }

        public void Display(Renderer r, float[] t, int w, int h, int[] pal)
        {
            BitmapData d = bitmap.LockBits(new Rectangle(0, 0, Renderer.W, Renderer.H), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            for (int y = 0; y < Renderer.H; y++) Marshal.Copy(r.Pixels, y * Renderer.W, new IntPtr(d.Scan0.ToInt64() + y * d.Stride), Renderer.W);
            bitmap.UnlockBits(d);
            temps = t; tw = w; th = h; hot = r.HotIndex; cold = r.ColdIndex; lo = r.Lo; hi = r.Hi; palette = pal;
            Invalidate();
        }
        public void ResetSpots() { spots.Clear(); spots.Add(new PointF(0.5f, 0.5f)); Invalidate(); }
        public string Format(float c) { return Fahrenheit ? (c * 1.8f + 32).ToString("0.0") + "\u00b0F" : c.ToString("0.0") + "\u00b0C"; }

        public Size PhotoSize { get { return Side ? new Size(1080, 1440 + (Osd ? 110 : 0)) : new Size(1440, 1080 + (Osd ? 110 : 0)); } }
        public Size VideoSize { get { return Side ? new Size(960, Osd ? 1376 : 1280) : new Size(1280, Osd ? 1072 : 960); } }
        /// <summary>Copies what is shown now, so that the copy can draw snapshots on another thread.</summary>
        public void CopyTo(ThermalPicture o)
        {
            using (Graphics g = Graphics.FromImage(o.bitmap))
            {
                g.CompositingMode = CompositingMode.SourceCopy; g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImage(bitmap, new Rectangle(0, 0, Renderer.W, Renderer.H), 0, 0, Renderer.W, Renderer.H, GraphicsUnit.Pixel);
            }
            o.temps = temps; o.tw = tw; o.th = th; o.hot = hot; o.cold = cold; o.lo = lo; o.hi = hi; o.palette = palette;
            o.Turn = Turn; o.Fahrenheit = Fahrenheit; o.ShowExtremes = ShowExtremes; o.Osd = Osd;
            o.spots.Clear(); o.spots.AddRange(spots);
        }
        public Bitmap Snapshot(Size s)
        {
            Bitmap b = new Bitmap(s.Width, s.Height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(b)) { g.Clear(Back); DrawScene(g, s.Width, s.Height).Dispose(); }
            return b;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Back);
            if (temps == null) return;
            shown.Dispose();
            shown = DrawScene(e.Graphics, ClientSize.Width, ClientSize.Height);
        }

        Matrix DrawScene(Graphics g, int vw, int vh)
        {
            float u = Math.Max(0.5f, Math.Min(vw, vh) / 480f), bar = Osd ? 36 * u : 0;
            float iw = Side ? Renderer.H : Renderer.W, ih = Side ? Renderer.W : Renderer.H;
            float s = Math.Max(0.01f, Math.Min(vw / iw, (vh - bar) / ih));
            Matrix m = new Matrix();
            m.Translate(-Renderer.W / 2f, -Renderer.H / 2f, MatrixOrder.Append);
            m.Rotate(Turn, MatrixOrder.Append);
            m.Scale(s, s, MatrixOrder.Append);
            m.Translate(vw / 2f, (vh - bar) / 2f, MatrixOrder.Append);
            if (temps == null) return m;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.Transform = m;
            using (ImageAttributes a = new ImageAttributes())
            {
                a.SetWrapMode(WrapMode.TileFlipXY); // stops the edges fading to black
                g.DrawImage(bitmap, new Rectangle(0, 0, Renderer.W, Renderer.H), 0, 0, Renderer.W, Renderer.H, GraphicsUnit.Pixel, a);
            }
            g.ResetTransform();
            if (!Osd) return m;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Font font = new Font("Segoe UI Semibold", 14 * u, GraphicsUnit.Pixel))
            {
                if (ShowExtremes)
                {
                    Marker(g, m, font, u, vw, (hot % tw + 0.5f) / tw, (hot / tw + 0.5f) / th, Color.FromArgb(255, 80, 64), temps[hot]);
                    Marker(g, m, font, u, vw, (cold % tw + 0.5f) / tw, (cold / tw + 0.5f) / th, Color.FromArgb(80, 180, 255), temps[cold]);
                }
                foreach (PointF p in spots) Marker(g, m, font, u, vw, p.X, p.Y, Color.White, Average(p));
                float y = vh - bar + 9 * u, x0 = 75 * u, x1 = vw - 75 * u;
                g.SmoothingMode = SmoothingMode.None;
                for (int i = 0; i < 256; i++)
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(palette[i])))
                        g.FillRectangle(b, x0 + (x1 - x0) * i / 256, y, (x1 - x0) / 256 + 1, 16 * u);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Label(g, font, u, Format(lo), x0 - 6 * u, y - 2 * u, Color.White, true);
                Label(g, font, u, Format(hi), x1 + 6 * u, y - 2 * u, Color.White, false);
            }
            return m;
        }

        float Average(PointF p)
        {
            int cx = Math.Min(tw - 1, (int)(p.X * tw)), cy = Math.Min(th - 1, (int)(p.Y * th)), n = 0;
            float sum = 0;
            for (int y = Math.Max(0, cy - 1); y <= Math.Min(th - 1, cy + 1); y++)
                for (int x = Math.Max(0, cx - 1); x <= Math.Min(tw - 1, cx + 1); x++, n++) sum += temps[y * tw + x];
            return sum / n;
        }
        void Marker(Graphics g, Matrix m, Font font, float u, int vw, float fx, float fy, Color color, float temp)
        {
            PointF[] p = { new PointF(fx * Renderer.W, fy * Renderer.H) };
            m.TransformPoints(p);
            float x = p[0].X, y = p[0].Y;
            for (int pass = 0; pass < 2; pass++)
                using (Pen pen = new Pen(pass == 0 ? Color.FromArgb(160, 0, 0, 0) : color, (pass == 0 ? 4 : 2) * u))
                {
                    g.DrawLine(pen, x - 9 * u, y, x + 9 * u, y);
                    g.DrawLine(pen, x, y - 9 * u, x, y + 9 * u);
                }
            bool left = x > vw - 80 * u;
            Label(g, font, u, Format(temp), x + (left ? -10 : 10) * u, Math.Max(0, y - 21 * u), color, left);
        }
        static void Label(Graphics g, Font font, float u, string s, float x, float y, Color color, bool right)
        {
            using (GraphicsPath path = new GraphicsPath())
            using (StringFormat f = new StringFormat(StringFormat.GenericTypographic) { Alignment = right ? StringAlignment.Far : StringAlignment.Near })
            using (Pen pen = new Pen(Color.FromArgb(200, 0, 0, 0), 3 * u) { LineJoin = LineJoin.Round })
            using (SolidBrush b = new SolidBrush(color))
            {
                path.AddString(s, font.FontFamily, (int)font.Style, font.Size, new PointF(x, y), f);
                g.DrawPath(pen, path); g.FillPath(b, path);
            }
        }

        // ---- mouse
        PointF Locate(Point at)
        {
            if (!shown.IsInvertible) return new PointF(-1, -1);
            using (Matrix i = shown.Clone())
            {
                i.Invert();
                PointF[] p = { at };
                i.TransformPoints(p);
                return new PointF(p[0].X / Renderer.W, p[0].Y / Renderer.H);
            }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (temps == null || e.Button != MouseButtons.Left) return;
            PointF p = Locate(e.Location);
            if (Aligning) { dragging = true; last = p; return; }
            if (!Osd || p.X < 0 || p.X >= 1 || p.Y < 0 || p.Y >= 1) return;
            int near = spots.FindIndex(q => Math.Sqrt(Math.Pow(q.X - p.X, 2) + Math.Pow((q.Y - p.Y) * 0.75, 2)) < 0.03);
            if (near >= 0) spots.RemoveAt(near);
            else { if (spots.Count >= 6) spots.RemoveAt(0); spots.Add(p); }
            Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Aligning || !dragging) return;
            PointF p = Locate(e.Location);
            if (Align != null) Align(p.X - last.X, p.Y - last.Y, 1);
            last = p;
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Aligning && Align != null) Align(0, 0, e.Delta > 0 ? 1.01f : 1 / 1.01f);
        }
        protected override void Dispose(bool disposing) { if (disposing) { bitmap.Dispose(); shown.Dispose(); } base.Dispose(disposing); }
    }
}
