using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace ThermalView
{
    /// <summary>Opens "OBS Virtual Camera" through DirectShow, as another program would, and saves the last picture it delivers.</summary>
    static class WebcamReader
    {
        [StructLayout(LayoutKind.Sequential)]
        class MediaType { public Guid Major, Sub; public int Fixed, Temporal, SampleSize; public Guid Format; public IntPtr Unknown; public int FormatSize; public IntPtr FormatData; }

        [ComImport, Guid("56a868a9-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IGraphBuilder
        {
            void AddFilter([MarshalAs(UnmanagedType.Interface)] IBaseFilter filter, [MarshalAs(UnmanagedType.LPWStr)] string name); // the rest is unused
        }
        [ComImport, Guid("93E5A4E0-2D50-11d2-ABFA-00A0C9C6E38D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICaptureGraphBuilder2
        {
            void SetFiltergraph([MarshalAs(UnmanagedType.Interface)] IGraphBuilder graph);
            void GetFiltergraph(out IntPtr graph);
            void SetOutputFileName(IntPtr a, IntPtr b, IntPtr c, IntPtr d);
            void FindInterface(IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e);
            [PreserveSig] int RenderStream(IntPtr category, IntPtr type, [MarshalAs(UnmanagedType.IUnknown)] object source, [MarshalAs(UnmanagedType.Interface)] IBaseFilter middle, [MarshalAs(UnmanagedType.Interface)] IBaseFilter sink);
        }
        [ComImport, Guid("56a86895-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IBaseFilter { }
        [ComImport, Guid("6B652FFF-11FE-4fce-92AD-0266B5D7C78F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISampleGrabber
        {
            void SetOneShot(bool on);
            void SetMediaType([In] MediaType t);
            void GetConnectedMediaType([Out] MediaType t);
            void SetBufferSamples(bool on);
            [PreserveSig] int GetCurrentBuffer(ref int size, IntPtr data);
            void GetCurrentSample(out IntPtr sample);
            void SetCallback(IGrab callback, int which);
        }
        [ComImport, Guid("0579154A-2B53-4994-B0D0-E773148EFF85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IGrab { [PreserveSig] int SampleCB(double t, IntPtr sample); [PreserveSig] int BufferCB(double t, IntPtr data, int size); }
        [ComImport, Guid("56a868b1-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        interface IMediaControl { void Run(); void Pause(); void Stop(); }

        [ComImport, Guid("56a86899-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMediaFilter { void GetClassID(out Guid id); void Stop(); void Pause(); void Run(long start); void GetState(int ms, out int state); void SetSyncSource(IntPtr clock); }

        sealed class Grab : IGrab
        {
            public int Frames; public byte[] Last;
            public int SampleCB(double t, IntPtr s) { return 0; }
            public int BufferCB(double t, IntPtr d, int n) { byte[] b = new byte[n]; Marshal.Copy(d, b, 0, n); Last = b; Interlocked.Increment(ref Frames); return 0; }
        }
        static int Byte(double v) { return (int)Math.Max(0, Math.Min(255, v)); }
        static object New(string id) { return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(id), true)); }

        public static int Run(string png, int ms)
        {
            object graph = New("e436ebb3-524f-11ce-9f53-0020af0ba770"), source = New("A3FCE0F5-3493-419F-958A-ABA1250EC20B");
            object grabber = New("C1F400A0-3F08-11d3-9F0B-006008039E37"), sink = New("C1F400A4-3F08-11d3-9F0B-006008039E37");
            ICaptureGraphBuilder2 build = (ICaptureGraphBuilder2)New("BF87B6E1-8C27-11d0-B3F0-00AA003761C5");
            build.SetFiltergraph((IGraphBuilder)graph);
            foreach (object f in new[] { source, grabber, sink }) ((IGraphBuilder)graph).AddFilter((IBaseFilter)f, "f" + f.GetHashCode());
            ISampleGrabber g = (ISampleGrabber)grabber;
            g.SetMediaType(new MediaType { Major = new Guid("73646976-0000-0010-8000-00AA00389B71"), Sub = new Guid("3231564E-0000-0010-8000-00AA00389B71") }); // NV12
            Marshal.ThrowExceptionForHR(build.RenderStream(IntPtr.Zero, IntPtr.Zero, source, (IBaseFilter)grabber, (IBaseFilter)sink));
            MediaType t = new MediaType(); g.GetConnectedMediaType(t);
            int w = Marshal.ReadInt32(t.FormatData, 52), h = Marshal.ReadInt32(t.FormatData, 56); // VIDEOINFOHEADER, then BITMAPINFOHEADER
            Grab got = new Grab(); g.SetBufferSamples(false); g.SetCallback(got, 1);
            ((IMediaFilter)graph).SetSyncSource(IntPtr.Zero); // take frames as they come, as live viewers do
            ((IMediaControl)graph).Run(); Thread.Sleep(ms); ((IMediaControl)graph).Stop();
            Console.WriteLine("webcam " + w + "x" + h + ", " + got.Frames + " frames in " + ms + " ms");
            if (got.Last == null) return 1;
            using (Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            {
                int[] px = new int[w * h];
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                {
                    int uv = w * h + y / 2 * w + (x & ~1);
                    double l = 1.164 * (got.Last[y * w + x] - 16), u = got.Last[uv] - 128, v = got.Last[uv + 1] - 128; // BT.601
                    px[y * w + x] = Byte(l + 1.596 * v) << 16 | Byte(l - 0.392 * u - 0.813 * v) << 8 | Byte(l + 2.017 * u);
                }
                BitmapData d = b.LockBits(new Rectangle(Point.Empty, b.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                Marshal.Copy(px, 0, d.Scan0, px.Length); b.UnlockBits(d);
                b.Save(png, ImageFormat.Png);
            }
            return 0;
        }
    }
}
