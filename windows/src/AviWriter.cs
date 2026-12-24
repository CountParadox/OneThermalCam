using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace ThermalView
{
    /// <summary>Writes a Motion JPEG .avi at a steady 10 frames a second, repeating pictures to keep real time. No sound.</summary>
    public sealed class AviWriter : IDisposable
    {
        const int Rate = 10;
        const long Limit = 1900L << 20; // plain AVI files must stay under 2 GB
        readonly FileStream file;
        readonly BinaryWriter w;
        readonly MemoryStream index = new MemoryStream();
        readonly int width, height;
        readonly DateTime start = DateTime.UtcNow;
        readonly ImageCodecInfo codec = Array.Find(ImageCodecInfo.GetImageEncoders(), c => c.FormatID == ImageFormat.Jpeg.Guid);
        readonly EncoderParameters quality = new EncoderParameters(1);
        byte[] last;
        int count, biggest;
        long moviStart;
        public readonly string Path;
        public Size Size { get { return new Size(width, height); } }
        public TimeSpan Elapsed { get { return DateTime.UtcNow - start; } }
        public bool Full { get { return file.Length > Limit; } }

        public AviWriter(string path, int width, int height)
        {
            Path = path; this.width = width; this.height = height;
            quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
            file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite);
            w = new BinaryWriter(file);
            Header();
        }
        void Tag(string s) { w.Write(Encoding.ASCII.GetBytes(s)); }

        void Header()
        {
            Tag("RIFF"); w.Write((int)(file.Length > 8 ? file.Length - 8 : 0)); Tag("AVI ");
            Tag("LIST"); w.Write(4 + 64 + 12 + 64 + 48); Tag("hdrl");
            Tag("avih"); w.Write(56);
            w.Write(1000000 / Rate); w.Write(biggest * Rate); w.Write(0); w.Write(0x10); w.Write(count); w.Write(0); w.Write(1);
            w.Write(biggest); w.Write(width); w.Write(height); w.Write(new byte[16]);
            Tag("LIST"); w.Write(4 + 64 + 48); Tag("strl");
            Tag("strh"); w.Write(56); Tag("vids"); Tag("MJPG");
            w.Write(0); w.Write(0); w.Write(0); w.Write(1); w.Write(Rate); w.Write(0); w.Write(count); w.Write(biggest); w.Write(-1); w.Write(0);
            w.Write((short)0); w.Write((short)0); w.Write((short)width); w.Write((short)height);
            Tag("strf"); w.Write(40); w.Write(40); w.Write(width); w.Write(height); w.Write((short)1); w.Write((short)24); Tag("MJPG");
            w.Write(width * height * 3); w.Write(new byte[16]);
            Tag("LIST"); w.Write(0); moviStart = file.Position; Tag("movi");
        }

        public void Add(Bitmap picture)
        {
            int due = (int)(Elapsed.TotalSeconds * Rate) + 1;
            while (last != null && count < due - 1) Put(last); // fill any gap with the previous picture
            if (count >= due) return;                          // faster than the video rate: skip
            using (MemoryStream m = new MemoryStream()) { picture.Save(m, codec, quality); last = m.ToArray(); }
            Put(last);
        }
        void Put(byte[] jpeg)
        {
            if (Full) return;
            BinaryWriter x = new BinaryWriter(index);
            x.Write(Encoding.ASCII.GetBytes("00dc")); x.Write(0x10); x.Write((int)(file.Position - moviStart)); x.Write(jpeg.Length);
            Tag("00dc"); w.Write(jpeg.Length); w.Write(jpeg);
            if (jpeg.Length % 2 == 1) w.Write((byte)0);
            biggest = Math.Max(biggest, jpeg.Length); count++;
        }
        public void Dispose()
        {
            int due = (int)(Elapsed.TotalSeconds * Rate);
            while (last != null && count < due && !Full) Put(last);
            int movi = (int)(file.Position - moviStart);
            Tag("idx1"); w.Write((int)index.Length); w.Write(index.ToArray());
            w.Flush(); file.Position = 0; Header();
            file.Position = moviStart - 4; w.Write(movi);
            w.Dispose(); file.Dispose(); quality.Dispose();
        }
    }
}
