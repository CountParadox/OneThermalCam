using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ThermalView
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(true));
        }
    }

    /// <summary>Small key=value settings file in the user's profile.</summary>
    sealed class Settings
    {
        readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ThermalView", "settings.txt");
        readonly Dictionary<string, string> values = new Dictionary<string, string>();
        readonly bool enabled;
        public Settings(bool enabled)
        {
            this.enabled = enabled;
            if (!enabled || !File.Exists(path)) return;
            try { foreach (string l in File.ReadAllLines(path)) { int i = l.IndexOf('='); if (i > 0) values[l.Substring(0, i)] = l.Substring(i + 1); } }
            catch (IOException) { }
        }
        public float Get(string k, float otherwise)
        {
            string s; float v;
            return values.TryGetValue(k, out s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : otherwise;
        }
        public bool Get(string k, bool otherwise) { return Get(k, otherwise ? 1f : 0f) != 0; }
        public void Set(string k, float v) { values[k] = v.ToString("R", CultureInfo.InvariantCulture); }
        public void Set(string k, bool v) { Set(k, v ? 1f : 0f); }
        public void Save()
        {
            if (!enabled) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                List<string> l = new List<string>();
                foreach (KeyValuePair<string, string> p in values) l.Add(p.Key + "=" + p.Value);
                File.WriteAllLines(path, l.ToArray());
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public sealed class MainForm : Form
    {
        static readonly Color Back = Color.FromArgb(16, 16, 20), Panel = Color.FromArgb(28, 28, 34), Accent = Color.FromArgb(255, 154, 60);
        const float SlideRange = 0.12f;

        // Everything in this block is guarded by gate: the camera thread and the window both use it.
        readonly object gate = new object();
        readonly Renderer renderer = new Renderer();
        readonly Aligner aligner = new Aligner();
        ThermalMath math;
        int[] raw, light;
        float[] smoothed, temps, detail;
        int w, h, lightW, lightH, paletteIndex, autoTick, agree;
        byte[] jpeg;
        bool frozen, detailOn, auto, fitNow, slideAcross, handAligning;
        float alignX, alignY, alignZoom, slide, autoX, autoY;

        readonly Settings settings;
        readonly ThermalPicture view = new ThermalPicture { Dock = DockStyle.Fill };
        readonly ListBox paletteList = new ListBox();
        readonly Button photo, video, freeze, lockRange, detailButton, autoButton, osd, webcamButton, driverButton;
        readonly TrackBar slider = new TrackBar { Minimum = -100, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false };
        readonly Label status = new Label(), message = new Label();
        readonly System.Windows.Forms.Timer messageTimer = new System.Windows.Forms.Timer { Interval = 4000 };
        readonly TableLayoutPanel side;
        UsbCamera camera;
        Thread demo;
        volatile bool demoOn;
        AviWriter recording;
        Webcam webcam;
        int pending, fpsCount;
        bool settingSlider;
        DateTime fpsStart = DateTime.UtcNow;
        string fps = "";

        public MainForm(bool real)
        {
            settings = new Settings(real);
            Text = "Thermal View";
            BackColor = Back; ForeColor = Color.White;
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(860, 860); MinimumSize = new Size(620, 780);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            Icon = MakeIcon();

            paletteIndex = Math.Max(0, Math.Min(Palettes.Names.Length - 1, (int)settings.Get("palette", 0f)));
            detailOn = settings.Get("detail", false); auto = settings.Get("auto", false); slideAcross = settings.Get("across", true);
            alignX = settings.Get("ax", 0f); alignY = settings.Get("ay", 0f); alignZoom = settings.Get("az", 1f); slide = settings.Get("slide", 0f);
            view.Turn = (int)settings.Get("rotation", 90f); view.Fahrenheit = settings.Get("fahrenheit", false); view.ShowExtremes = settings.Get("extremes", true);
            RebuildMath();

            side = new TableLayoutPanel { Dock = DockStyle.Right, Width = 230, BackColor = Panel, Padding = new Padding(10), ColumnCount = 2 };
            side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            photo = Add("Photo", 0, 0, 1, 52, SavePhoto);
            video = Add("Video", 0, 1, 1, 52, ToggleVideo);
            photo.BackColor = Color.White; photo.ForeColor = Color.Black; video.BackColor = Color.FromArgb(229, 57, 53);
            paletteList.DrawMode = DrawMode.OwnerDrawFixed; paletteList.ItemHeight = 26; paletteList.BorderStyle = BorderStyle.None;
            paletteList.BackColor = Panel; paletteList.Dock = DockStyle.Fill; paletteList.IntegralHeight = false; paletteList.Margin = new Padding(3, 8, 3, 8);
            paletteList.AccessibleName = "Palette";
            paletteList.Items.AddRange(Palettes.Names);
            paletteList.DrawItem += DrawPalette;
            paletteList.SelectedIndex = paletteIndex;
            paletteList.SelectedIndexChanged += (s, e) =>
            {
                lock (gate) paletteIndex = paletteList.SelectedIndex;
                settings.Set("palette", (float)paletteIndex); Redraw();
            };
            side.Controls.Add(paletteList, 0, 1); side.SetColumnSpan(paletteList, 2);
            freeze = Add("Freeze", 2, 0, 1, 34, () => { lock (gate) frozen = !frozen; Labels(); if (frozen) status.Text = "Frozen"; });
            lockRange = Add("Lock range", 2, 1, 1, 34, () =>
            {
                lock (gate) renderer.Locked = !renderer.Locked;
                Labels();
                Say(renderer.Locked ? "Colours locked to " + view.Format(renderer.Lo) + " \u2013 " + view.Format(renderer.Hi) + ". They won't shift as the scene changes."
                    : "Colours adjust to the scene again");
            });
            detailButton = Add("Detail", 3, 0, 1, 34, () =>
            {
                lock (gate) { detailOn = !detailOn; if (detailOn) DecodeLight(); BuildDetail(); }
                settings.Set("detail", detailOn); Labels(); Redraw();
            });
            autoButton = Add("Auto align", 3, 1, 1, 34, () =>
            {
                lock (gate) { auto = !auto; agree = 0; if (!auto) KeepAuto(); }
                settings.Set("auto", auto); Labels();
            });
            slider.Dock = DockStyle.Fill; slider.BackColor = Panel; slider.AccessibleName = "Detail distance"; slider.Height = 30;
            slider.ValueChanged += (s, e) =>
            {
                if (settingSlider) return;
                lock (gate) { if (auto) KeepAuto(); auto = false; slide = slider.Value / 100f; BuildDetail(); }
                settings.Set("slide", slide); settings.Set("auto", false); Labels();
                if (frozen) Redraw();
            };
            side.Controls.Add(slider, 0, 4); side.SetColumnSpan(slider, 2);
            osd = Add("Turn off OSD", 5, 0, 1, 34, () =>
            {
                view.Osd = !view.Osd; view.Invalidate(); Labels();
                if (!view.Osd) Say("OSD off for the picture, photos and video until you next open the app");
            });
            Add("Rotate", 5, 1, 1, 34, () => { view.Turn = (view.Turn + 90) % 360; settings.Set("rotation", (float)view.Turn); view.Invalidate(); });
            Button folder = Add("Open folder", 6, 0, 1, 34, OpenFolder);
            Button more = null;
            more = Add("More\u2026", 6, 1, 1, 34, () => MoreMenu().Show(more, new Point(0, 0), ToolStripDropDownDirection.AboveLeft));
            webcamButton = Add("Use as webcam", 7, 0, 2, 34, ToggleWebcam);
            driverButton = Add("Set up camera driver", 8, 0, 2, 40, DriverHelp);
            driverButton.BackColor = Accent; driverButton.ForeColor = Color.Black; driverButton.Visible = false;
            for (int i = 0; i < 9; i++) side.RowStyles.Add(i == 1 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));

            status.Dock = DockStyle.Top; status.Height = 30; status.TextAlign = ContentAlignment.MiddleLeft; status.Padding = new Padding(8, 0, 0, 0);
            status.ForeColor = Color.FromArgb(208, 208, 216);
            message.Dock = DockStyle.Bottom; message.Height = 44; message.TextAlign = ContentAlignment.MiddleCenter; message.BackColor = Color.FromArgb(40, 40, 50); message.Visible = false;
            messageTimer.Tick += (s, e) => { message.Visible = false; messageTimer.Stop(); };
            Controls.Add(view); Controls.Add(message); Controls.Add(status); Controls.Add(side);
            view.Align += (dx, dy, zoom) =>
            {
                lock (gate) { alignX += dx; alignY += dy; alignZoom = Math.Max(0.5f, Math.Min(3, alignZoom * zoom)); if (frozen) BuildDetail(); }
                if (frozen) Redraw();
            };
            ShowSlide(slide);
            Labels();
            if (real) Shown += (s, e) => { camera = new UsbCamera(OnFrame, OnState); };
        }

        Button Add(string text, int row, int col, int span, int height, Action click)
        {
            Button b = new Button { Text = text, Dock = DockStyle.Fill, Height = height, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(48, 48, 58), ForeColor = Color.White, Margin = new Padding(3) };
            b.FlatAppearance.BorderSize = 0;
            b.Click += (s, e) => click();
            side.Controls.Add(b, col, row);
            if (span > 1) side.SetColumnSpan(b, span);
            return b;
        }
        static Icon MakeIcon()
        {
            using (Bitmap b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    int[] c = { 0xFFB000, 0xE8402A, 0xFFF3B0 }, r = { 15, 10, 5 };
                    for (int i = 0; i < 3; i++) using (SolidBrush s = new SolidBrush(Color.FromArgb(255, Color.FromArgb(c[i])))) g.FillEllipse(s, 16 - r[i], 16 - r[i], 2 * r[i], 2 * r[i]);
                }
                return Icon.FromHandle(b.GetHicon());
            }
        }
        void DrawPalette(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            int[] t = Palettes.Table(e.Index);
            Rectangle r = Rectangle.Inflate(e.Bounds, -2, -2);
            for (int x = 0; x < r.Width; x++)
                using (Pen p = new Pen(Color.FromArgb(t[x * 255 / Math.Max(1, r.Width - 1)]))) e.Graphics.DrawLine(p, r.X + x, r.Y, r.X + x, r.Bottom - 1);
            if ((e.State & DrawItemState.Selected) != 0) using (Pen p = new Pen(Color.White, 2)) e.Graphics.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            Rectangle s = r; s.Offset(1, 1);
            const TextFormatFlags f = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(e.Graphics, Palettes.Names[e.Index], Font, s, Color.Black, f);
            TextRenderer.DrawText(e.Graphics, Palettes.Names[e.Index], Font, r, Color.White, f);
        }
        void Labels()
        {
            freeze.ForeColor = frozen ? Accent : Color.White;
            lockRange.Text = renderer.Locked ? "Range locked" : "Lock range"; lockRange.ForeColor = renderer.Locked ? Accent : Color.White;
            detailButton.ForeColor = detailOn ? Accent : Color.White;
            autoButton.ForeColor = auto && detailOn ? Accent : Color.White;
            autoButton.Enabled = slider.Enabled = detailOn;
            osd.Text = view.Osd ? "Turn off OSD" : "Turn on OSD"; osd.ForeColor = view.Osd ? Color.White : Accent;
            webcamButton.Text = webcam == null ? "Use as webcam" : "Stop webcam"; webcamButton.ForeColor = webcam == null ? Color.White : Accent;
            video.Text = recording == null ? "Video" : "Stop";
        }
        void Say(string s) { message.Text = s; message.Visible = true; messageTimer.Stop(); messageTimer.Start(); }
        void ShowSlide(float v) { settingSlider = true; slider.Value = (int)Math.Round(Math.Max(-1, Math.Min(1, v)) * 100); settingSlider = false; }
        void Post(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }

        // ---- camera and demo
        void OnState(CameraState s, string text)
        {
            Post(() =>
            {
                driverButton.Visible = s == CameraState.NeedsDriver;
                if (s == CameraState.Streaming) { StopDemo(); return; }
                if (!demoOn) { status.Text = text; if (webcam != null) webcam.ShowText(text); } // not a stale picture
            });
        }
        public void StartDemo()
        {
            if (demoOn) return;
            demoOn = true;
            demo = new Thread(() =>
            {
                Random r = new Random();
                for (int n = 0; demoOn; n++) { OnFrame(DemoFrame(n, r)); Thread.Sleep(111); }
            }) { IsBackground = true, Name = "demo" };
            demo.Start();
        }
        void StopDemo() { demoOn = false; }
        public static Frame DemoFrame(int n, Random r)
        {
            Frame f = new Frame { Width = 160, Height = 120, Raw = new int[160 * 120], Status = "" };
            double cx = 80 + 40 * Math.Sin(n * 0.05), cy = 60 + 25 * Math.Cos(n * 0.07);
            for (int y = 0; y < 120; y++) for (int x = 0; x < 160; x++)
            {
                double a = (x - cx) * (x - cx) + (y - cy) * (y - cy), c = (x - 125) * (x - 125) + (y - 30) * (y - 30);
                f.Raw[y * 160 + x] = (int)(2980 + y * 0.4 + 420 * Math.Exp(-a / 350) - 160 * Math.Exp(-c / 200) + r.NextDouble() * 4 - 2);
            }
            return f;
        }

        void OnFrame(Frame f)
        {
            if (f.Calibrating) { Post(() => status.Text = "Calibrating\u2026"); return; }
            lock (gate)
            {
                if (frozen) return;
                if (smoothed == null || smoothed.Length != f.Raw.Length) smoothed = Array.ConvertAll(f.Raw, v => (float)v);
                // Average out sensor noise where the scene is still; follow real changes at once.
                for (int i = 0; i < smoothed.Length; i++)
                {
                    float d = f.Raw[i] - smoothed[i];
                    smoothed[i] += Math.Abs(d) > 12 ? d : d * 0.5f;
                }
                w = f.Width; h = f.Height; raw = f.Raw; jpeg = f.Jpeg;
                if (detailOn) { DecodeLight(); AutoAlign(); BuildDetail(); } else detail = null;
                Render();
            }
            fpsCount++;
            double s = (DateTime.UtcNow - fpsStart).TotalSeconds;
            if (s > 2) { fps = (fpsCount / s).ToString("0.0") + " frames/s"; fpsStart = DateTime.UtcNow; fpsCount = 0; }
            Publish(true);
        }
        void Render() // gate held
        {
            float[] t = new float[smoothed.Length];
            for (int i = 0; i < t.Length; i++) t[i] = math.Celsius((int)Math.Floor(smoothed[i] + 0.5f));
            temps = t;
            renderer.Render(t, w, h, Palettes.Table(paletteIndex), detail);
        }
        void Publish(bool live)
        {
            if (Interlocked.Exchange(ref pending, 1) == 1) return; // window is behind: skip, never queue up
            if (!IsHandleCreated) { pending = 0; return; }
            Post(() =>
            {
                Interlocked.Exchange(ref pending, 0);
                lock (gate) if (temps != null) view.Display(renderer, temps, w, h, Palettes.Table(paletteIndex));
                RecordFrame();
                if (webcam != null && view.HasPicture) webcam.Show(view);
                if (!live) return;
                UsbCamera c = camera;
                status.Text = (recording != null ? "\u25CF Recording " + recording.Elapsed.ToString("m\\:ss") : (demoOn ? "Demo   " : "Live   ") + fps)
                    + (c != null && !demoOn && c.BatteryPercent >= 0 ? "     Camera battery " + c.BatteryPercent + "%" : "");
            });
        }
        void Redraw() { lock (gate) if (smoothed != null) Render(); Publish(false); }
        void RebuildMath() { ThermalMath m = new ThermalMath(settings.Get("emissivity", 0.95f), settings.Get("offset", 0f)); lock (gate) math = m; }

        // ---- detail (gate held in all of these)
        void DecodeLight()
        {
            light = null;
            if (jpeg == null || jpeg.Length == 0) return;
            try
            {
                using (MemoryStream m = new MemoryStream(jpeg))
                using (Bitmap b = new Bitmap(m))
                {
                    int f = Math.Max(1, b.Width / 640), bw = b.Width, bh = b.Height;
                    BitmapData d = b.LockBits(new Rectangle(0, 0, bw, bh), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    byte[] px = new byte[d.Stride * bh];
                    Marshal.Copy(d.Scan0, px, 0, px.Length);
                    int stride = d.Stride;
                    b.UnlockBits(d);
                    lightW = bw / f; lightH = bh / f;
                    int[] l = new int[lightW * lightH];
                    for (int y = 0; y < lightH; y++) for (int x = 0; x < lightW; x++)
                    {
                        int sum = 0;
                        for (int j = 0; j < f; j++) for (int i = 0; i < f; i++)
                        {
                            int o = (y * f + j) * stride + (x * f + i) * 3;
                            sum += px[o + 2] + 2 * px[o + 1] + px[o];
                        }
                        l[y * lightW + x] = sum / (4 * f * f);
                    }
                    light = l;
                }
            }
            catch (ArgumentException) { }       // damaged photo: carry on without outlines
            catch (ExternalException) { }
        }
        // The slider runs along one side of the sensor.
        float SlideX { get { return slideAcross ? 0 : slide * SlideRange; } }
        float SlideY { get { return slideAcross ? slide * SlideRange : 0; } }

        /// <summary>Folds the automatic correction into the slider and the hand alignment, so nothing jumps.</summary>
        void KeepAuto()
        {
            float along = slideAcross ? autoY : autoX;
            float s = Math.Max(-1, Math.Min(1, slide + along / SlideRange)), moved = (s - slide) * SlideRange;
            slide = s;
            alignX += autoX - (slideAcross ? 0 : moved);
            alignY += autoY - (slideAcross ? moved : 0);
            autoX = autoY = 0;
            KeepAlignment();
        }
        void KeepAlignment() { settings.Set("ax", alignX); settings.Set("ay", alignY); settings.Set("az", alignZoom); settings.Set("slide", slide); }

        /// <summary>Matches edges between the two cameras. When it is not sure it leaves things as they are.</summary>
        void AutoAlign()
        {
            if (light == null || handAligning) return;
            if (fitNow)
            {
                fitNow = false;
                bool ok = aligner.Load(Scaled(), w, h, light, lightW, lightH) && aligner.Fit();
                if (ok) { autoX = autoY = 0; alignZoom = aligner.Zoom; alignX = aligner.X - SlideX; alignY = aligner.Y - SlideY; }
                Post(() =>
                {
                    if (ok) lock (gate) KeepAlignment();
                    Say(ok ? "Detail lined up" : "Couldn't line it up. Aim at something with clear warm and cold edges.");
                });
            }
            else if (auto && autoTick++ % 3 == 0)
            {
                float bx = alignX + SlideX, by = alignY + SlideY;
                if (!aligner.Load(Scaled(), w, h, light, lightW, lightH) || !aligner.Track(bx, by, alignZoom)) { agree = 0; return; }
                float dx = aligner.X - bx - autoX, dy = aligner.Y - by - autoY;
                // A big jump must show up three times running before it is believed.
                if (Math.Sqrt(Math.Pow(dx * 160, 2) + Math.Pow(dy * 120, 2)) > 3 && ++agree < 3) return;
                agree = 0;
                autoX += dx * 0.4f; autoY += dy * 0.4f;
                float shown = slide + (slideAcross ? autoY : autoX) / SlideRange;
                Post(() => { if (auto) ShowSlide(shown); });
            }
        }
        float[] Scaled() { return Array.ConvertAll(smoothed, v => v * 0.025f); }

        /// <summary>Fine edges from the ordinary camera, to sharpen the thermal picture.</summary>
        void BuildDetail()
        {
            detail = null;
            if (!detailOn || light == null) return;
            int bw = lightW, bh = lightH;
            int[] px = light;
            float ax = alignX + autoX + SlideX, ay = alignY + autoY + SlideY;
            float[] o = new float[Renderer.W * Renderer.H];
            for (int y = 0; y < Renderer.H; y++)
            {
                int sy = (int)(((y + 0.5f) / Renderer.H - 0.5f - ay) / alignZoom * bh + bh / 2f);
                if (sy < 2 || sy >= bh - 2) continue;
                for (int x = 0; x < Renderer.W; x++)
                {
                    int sx = (int)(((x + 0.5f) / Renderer.W - 0.5f - ax) / alignZoom * bw + bw / 2f);
                    if (sx < 2 || sx >= bw - 2) continue;
                    int i = sy * bw + sx;
                    float e = px[i] - (px[i - 2] + px[i + 2] + px[i - 2 * bw] + px[i + 2 * bw]) / 4f;
                    o[y * Renderer.W + x] = Math.Abs(e) < 3 ? 0 : Math.Max(-90, Math.Min(90, e * 2.5f));
                }
            }
            detail = o;
        }

        // ---- photo and video
        static string Folder(Environment.SpecialFolder f) { string p = Path.Combine(Environment.GetFolderPath(f), "ThermalView"); Directory.CreateDirectory(p); return p; }
        static string Stamp() { return "thermal_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture); }
        void SavePhoto()
        {
            if (!view.HasPicture) { Say("No picture yet"); return; }
            try
            {
                using (Bitmap b = view.Snapshot(view.PhotoSize)) b.Save(Path.Combine(Folder(Environment.SpecialFolder.MyPictures), Stamp() + ".png"), ImageFormat.Png);
                Say("Saved to Pictures\\ThermalView");
            }
            catch (Exception e) { if (!FileProblem(e)) throw; Say("Could not save: " + e.Message); }
        }
        static bool FileProblem(Exception e) { return e is IOException || e is UnauthorizedAccessException || e is ExternalException; }
        void ToggleVideo()
        {
            if (recording != null) { StopVideo(null); return; }
            if (!view.HasPicture) { Say("No picture yet"); return; }
            try
            {
                Size s = view.VideoSize;
                recording = new AviWriter(Path.Combine(Folder(Environment.SpecialFolder.MyVideos), Stamp() + ".avi"), s.Width, s.Height);
                RecordFrame();
            }
            catch (Exception e) { if (!FileProblem(e)) throw; Say("Could not record: " + e.Message); }
            Labels();
        }
        void RecordFrame()
        {
            if (recording == null) return;
            try { using (Bitmap b = view.Snapshot(recording.Size)) recording.Add(b); }
            catch (Exception e) { if (!FileProblem(e)) throw; StopVideo("Recording stopped: " + e.Message); return; }
            if (recording.Full) StopVideo("Recording reached its size limit and was saved to Videos\\ThermalView");
        }
        void StopVideo(string why)
        {
            if (recording == null) return;
            AviWriter r = recording; recording = null;
            try { r.Dispose(); Say(why ?? "Saved to Videos\\ThermalView"); }
            catch (Exception e) { if (!FileProblem(e)) throw; Say("The video could not be finished: " + e.Message); }
            Labels();
        }
        void ToggleWebcam()
        {
            if (webcam != null) { webcam.Dispose(); webcam = null; Labels(); Say("Webcam stopped"); return; }
            if (!Webcam.Installed)
            {
                Label l = new Label { AutoSize = true, MaximumSize = new Size(480, 0), Text = "This uses the virtual camera that comes with OBS Studio, a free program. Install OBS once, then press \"Use as webcam\" again. OBS does not need to be open." };
                using (Form d = Dialog("Use as webcam", l, "Open OBS website", () =>
                {
                    try { Process.Start("https://obsproject.com/"); } catch (System.ComponentModel.Win32Exception) { }
                    return true;
                })) d.ShowDialog(this);
                return;
            }
            try { webcam = new Webcam(); }
            catch (IOException) { Say("The virtual camera is busy. Stop it in OBS, or close the program that was using it, and try again"); return; }
            catch (UnauthorizedAccessException e) { Say("Could not start the webcam: " + e.Message); return; }
            if (view.HasPicture) webcam.Show(view); else webcam.ShowText(status.Text);
            Labels();
            Say("Webcam on. Choose \"OBS Virtual Camera\" in the other program");
        }
        void OpenFolder()
        {
            string p = Folder(Environment.SpecialFolder.MyPictures), v = Folder(Environment.SpecialFolder.MyVideos);
            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add("Photos", null, (s, e) => Process.Start("explorer.exe", "\"" + p + "\""));
            m.Items.Add("Videos", null, (s, e) => Process.Start("explorer.exe", "\"" + v + "\""));
            m.Show(Cursor.Position);
        }

        // ---- menu and dialogs
        ContextMenuStrip MoreMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add(view.Fahrenheit ? "Show \u00b0C" : "Show \u00b0F", null, (s, e) => { view.Fahrenheit = !view.Fahrenheit; settings.Set("fahrenheit", view.Fahrenheit); view.Invalidate(); });
            m.Items.Add(view.ShowExtremes ? "Hide hot/cold markers" : "Show hot/cold markers", null, (s, e) => { view.ShowExtremes = !view.ShowExtremes; settings.Set("extremes", view.ShowExtremes); view.Invalidate(); });
            m.Items.Add("Reset spots", null, (s, e) => view.ResetSpots());
            m.Items.Add("Set temperature range\u2026", null, (s, e) => RangeDialog());
            m.Items.Add("Emissivity and correction\u2026", null, (s, e) => CorrectionDialog());
            m.Items.Add(new ToolStripSeparator());
            ToolStripItem fit = m.Items.Add("Fit detail automatically once", null, (s, e) => { if (frozen) Say("Unfreeze first"); else lock (gate) fitNow = true; });
            ToolStripItem hand = m.Items.Add(view.Aligning ? "Finish aligning" : "Align detail by hand (drag, scroll to zoom)", null, (s, e) =>
            {
                view.Aligning = !view.Aligning;
                lock (gate) { handAligning = view.Aligning; if (handAligning) { alignX += autoX; alignY += autoY; autoX = autoY = 0; } else KeepAlignment(); }
            });
            m.Items.Add(slideAcross ? "Slider moves detail the other way" : "Slider moves detail the first way", null, (s, e) =>
            {
                lock (gate) { slideAcross = !slideAcross; BuildDetail(); }
                settings.Set("across", slideAcross); Redraw();
            });
            fit.Enabled = detailOn; hand.Enabled = detailOn || view.Aligning;
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(demoOn ? "Stop demo" : "Demo without camera", null, (s, e) => { if (demoOn) { StopDemo(); status.Text = "Demo stopped"; } else StartDemo(); });
            m.Items.Add("Camera driver help", null, (s, e) => DriverHelp());
            m.Items.Add("Camera information", null, (s, e) => Information());
            return m;
        }
        Form Dialog(string title, Control body, string ok, Func<bool> accept)
        {
            Form d = new Form { Text = title, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
                ShowInTaskbar = false, Font = Font, AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            FlowLayoutPanel all = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12), WrapContents = false };
            FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 10, 0, 0) };
            Button yes = new Button { Text = ok, AutoSize = true }, no = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
            yes.Click += (s, e) => { if (accept()) d.Close(); };
            row.Controls.Add(yes); row.Controls.Add(no);
            all.Controls.Add(body); all.Controls.Add(row); d.Controls.Add(all);
            d.AcceptButton = yes; d.CancelButton = no;
            return d;
        }
        bool TwoNumbers(string title, string la, float a, string lb, float b, string ok, Func<float, float, string> use)
        {
            TableLayoutPanel t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1 };
            TextBox x = new TextBox { Text = a.ToString("0.00"), Width = 120 }, y = new TextBox { Text = b.ToString("0.00"), Width = 120 };
            t.Controls.Add(new Label { Text = la, AutoSize = true }); t.Controls.Add(x);
            t.Controls.Add(new Label { Text = lb, AutoSize = true, Margin = new Padding(3, 8, 3, 0) }); t.Controls.Add(y);
            using (Form d = Dialog(title, t, ok, () =>
            {
                float p, q;
                string problem = float.TryParse(x.Text, out p) && float.TryParse(y.Text, out q) ? use(p, q) : "Enter two numbers";
                if (problem != null) MessageBox.Show(problem, title);
                return problem == null;
            })) d.ShowDialog(this);
            return true;
        }
        void RangeDialog()
        {
            bool f = view.Fahrenheit;
            Func<float, float> show = c => f ? c * 1.8f + 32 : c, read = v => f ? (v - 32) / 1.8f : v;
            TwoNumbers("Temperature range", "Lowest", show(renderer.Lo), "Highest", show(renderer.Hi), "Lock to this", (a, b) =>
            {
                if (!(b > a)) return "Highest must be above lowest";
                lock (gate) { renderer.Lo = read(a); renderer.Hi = read(b); renderer.Locked = true; }
                Labels(); Redraw(); return null;
            });
        }
        void CorrectionDialog()
        {
            TwoNumbers("Emissivity and correction", "Emissivity (0.1 to 1; skin, wood and paint are about 0.95)", settings.Get("emissivity", 0.95f),
                "Correction in \u00b0C, added to every reading", settings.Get("offset", 0f), "Save", (a, b) =>
            {
                if (!(a >= 0.1f && a <= 1)) return "Emissivity must be 0.1 to 1";
                settings.Set("emissivity", a); settings.Set("offset", b); RebuildMath(); Redraw(); return null;
            });
        }
        void DriverHelp()
        {
            Label l = new Label { AutoSize = true, MaximumSize = new Size(520, 0), Text =
                "The camera needs a driver called libusbK, set up once with a free tool called Zadig. You need to be an administrator. (Windows' own WinUSB driver opens the camera but cannot start it.)\r\n\r\n"
                + "1.  Plug in the camera and switch it on.\r\n"
                + "2.  Open Zadig (button below goes to its website). Tick Options > List All Devices, and untick Options > Ignore Hubs or Composite Parents.\r\n"
                + "3.  Choose \"FLIR ONE Camera\", or \"FLIR ONE Camera (Composite Parent)\". The USB ID must read 09CB 1996. Do not change any other device: it would stop working.\r\n"
                + "4.  Right of the green arrow, choose libusbK, then click Replace Driver.\r\n"
                + "5.  Unplug the camera, plug it in again and switch it on.\r\n\r\n"
                + "To undo it: in Device Manager, right-click the camera > Uninstall device, tick the box to remove the driver, then plug it in again." };
            using (Form d = Dialog("Camera driver", l, "Open Zadig website", () =>
            {
                try { Process.Start("https://zadig.akeo.ie/"); } catch (System.ComponentModel.Win32Exception) { }
                return false;
            })) d.ShowDialog(this);
        }
        void Information()
        {
            string s = "Windows " + Environment.OSVersion.Version + (Environment.Is64BitProcess ? ", 64-bit" : ", 32-bit") + "\r\n";
            lock (gate) if (raw != null)
            {
                int a = int.MaxValue, b = 0;
                foreach (int v in raw) { a = Math.Min(a, v); b = Math.Max(b, v); }
                s += "Sensor: " + w + "x" + h + ", raw " + a + " to " + b + "\r\n";
            }
            s += camera == null ? "Camera not started" : camera.Report();
            TextBox t = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Size = new Size(560, 360), Text = s };
            using (Form d = Dialog("Camera information", t, "Copy", () => { try { Clipboard.SetText(s); } catch (ExternalException) { } return false; })) d.ShowDialog(this);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            StopVideo(null); StopDemo();
            if (webcam != null) { webcam.Dispose(); webcam = null; }
            if (camera != null) camera.Dispose();
            settings.Save();
            base.OnFormClosing(e);
        }
    }
}
