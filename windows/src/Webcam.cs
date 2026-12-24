using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ThermalView
{
    /// <summary>
    /// Shows the picture as a webcam by feeding the "OBS Virtual Camera" that OBS Studio installs. OBS itself need not run.
    /// The two sides share a named block of memory: an 80-byte header, then three NV12 frames, each after a 32-byte timestamp area.
    /// </summary>
    public sealed class Webcam : IDisposable
    {
        public const int Width = 1920, Height = 1080; // what the virtual camera offers first, so it need not rescale
        const string MemoryName = "OBSVirtualCamVideo";
        const string FilterKey = "CLSID\\{A3FCE0F5-3493-419F-958A-ABA1250EC20B}\\InprocServer32";
        const int FrameBytes = Width * Height * 3 / 2, Slot = (FrameBytes + 32 + 31) & ~31, First = 96;
        const uint Ready = 2, Stopping = 3;

        readonly MemoryMappedFile memory;
        readonly MemoryMappedViewAccessor view;
        readonly object gate = new object();
        readonly System.Threading.Timer timer;
        readonly byte[] frame = new byte[FrameBytes];
        uint written;
        int busy, textCount;
        readonly ThermalPicture copy = new ThermalPicture();
        bool closed;

        public static bool Installed
        {
            get { using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(FilterKey)) return k != null; }
        }

        /// <exception cref="IOException">Something else, such as OBS, is already feeding the virtual camera.</exception>
        public Webcam()
        {
            memory = MemoryMappedFile.CreateNew(MemoryName, First + 3L * Slot);
            view = memory.CreateViewAccessor();
            for (int i = 0; i < 3; i++) view.Write(12 + 4 * i, (uint)(First + i * Slot));
            view.Write(28, (uint)Width); view.Write(32, (uint)Height);
            view.Write(40, 666666UL); // 100 ns units between frames
            view.Write(8, 1u); // starting
            ShowText("Starting\u2026");
            // Repeats the last picture as well: programs drop the camera if nothing new arrives for a few seconds.
            timer = new System.Threading.Timer(s => Send(), null, 0, 66);
        }

        void Send()
        {
            lock (gate)
            {
                if (closed) return;
                uint n = written + 1;
                long at = First + (n % 3) * Slot;
                view.Write(0, n);
                view.Write(at, (ulong)(DateTime.UtcNow.Ticks * 100));
                view.WriteArray(at + 32, frame, 0, FrameBytes);
                Thread.MemoryBarrier();
                view.Write(4, n);
                view.Write(8, Ready);
                written = n;
            }
        }

        /// <summary>Shows a picture as large as fits, with plain bars beside it.</summary>
        public void Show(ThermalPicture picture)
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return; // still drawing the last one: skip, never queue up
            picture.CopyTo(copy);
            int before = textCount;
            // Drawing at this size is slow enough to make the window sluggish, so do it elsewhere.
            ThreadPool.QueueUserWorkItem(x =>
            {
                try
                {
                    Size s = copy.VideoSize;
                    double k = Math.Min(Width / (double)s.Width, Height / (double)s.Height);
                    Size fit = new Size((int)(s.Width * k), (int)(s.Height * k));
                    using (Bitmap b = copy.Snapshot(fit)) 
                        Compose(g => g.DrawImageUnscaled(b, (Width - fit.Width) / 2, (Height - fit.Height) / 2), before); // unless a message came since
                }
                finally { Interlocked.Exchange(ref busy, 0); }
            });
        }
        public void ShowText(string text)
        {
            int n; lock (gate) n = ++textCount;
            Compose(g =>
            {
                using (Font f = new Font("Segoe UI", 48, GraphicsUnit.Pixel))
                using (StringFormat c = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(text, f, Brushes.White, new RectangleF(100, 0, Width - 200, Height), c);
            }, n);
        }

        void Compose(Action<Graphics> draw, int expected)
        {
            using (Bitmap b = new Bitmap(Width, Height, PixelFormat.Format32bppRgb))
            {
                b.SetResolution(96, 96);
                using (Graphics g = Graphics.FromImage(b)) { g.Clear(Color.FromArgb(16, 16, 20)); draw(g); }
                BitmapData d = b.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                byte[] px = new byte[Width * Height * 4];
                Marshal.Copy(d.Scan0, px, 0, px.Length); // stride is exactly Width * 4 for 32-bit pixels
                b.UnlockBits(d);
                byte[] next = ToNv12(px, Width, Height);
                lock (gate) if (textCount == expected) Buffer.BlockCopy(next, 0, frame, 0, FrameBytes);
            }
        }

        /// <summary>BGRX to NV12, BT.601 limited range: full-size brightness, then half-size U and V interleaved.</summary>
        public static byte[] ToNv12(byte[] p, int w, int h)
        {
            byte[] o = new byte[w * h * 3 / 2];
            Parallel.For(0, h / 2, r =>
            {
                for (int y = 2 * r; y < 2 * r + 2; y++)
                    for (int x = 0, i = y * w * 4, j = y * w; x < w; x++, i += 4, j++)
                        o[j] = (byte)((66 * p[i + 2] + 129 * p[i + 1] + 25 * p[i] + 128 >> 8) + 16);
                for (int x = 0, a = 2 * r * w * 4, c = a + w * 4, j = w * h + r * w; x < w; x += 2, a += 8, c += 8, j += 2)
                {
                    int b = p[a] + p[a + 4] + p[c] + p[c + 4] >> 2, g = p[a + 1] + p[a + 5] + p[c + 1] + p[c + 5] >> 2, red = p[a + 2] + p[a + 6] + p[c + 2] + p[c + 6] >> 2;
                    o[j] = (byte)((-38 * red - 74 * g + 112 * b + 128 >> 8) + 128);
                    o[j + 1] = (byte)((112 * red - 94 * g - 18 * b + 128 >> 8) + 128);
                }
            });
            return o;
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (closed) return;
                closed = true;
                view.Write(8, Stopping);
            }
            timer.Dispose(); view.Dispose(); memory.Dispose();
        }
    }
}
