// Talks to the FLIR One through the libusbK driver: endpoint 1 = messages, 3 = files, 5 = frames.
// Windows' own WinUSB driver cannot be used. The camera starts streaming on a SET_INTERFACE request for alternate
// setting 1, which declares no endpoints, and WinUSB reports success for that request without ever sending it.
// Do not send GET_INTERFACE to the camera, or messages to endpoint 2: both were seen to make it drop off the bus.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ThermalView
{
    public enum CameraState { Searching, NeedsDriver, Starting, Streaming, Error }

    public sealed class UsbCamera : IDisposable
    {
        const string HardwareId = "vid_09cb&pid_1996";
        static readonly Regex Battery = new Regex("\"percentage\":(\\d{1,3})");

        readonly Action<Frame> onFrame;
        readonly Action<CameraState, string> onState;
        readonly FrameParser parser;
        readonly StringBuilder log = new StringBuilder();
        readonly Thread worker;
        volatile bool running = true;
        int frames;
        long lastFrameTicks;
        public volatile int BatteryPercent = -1;

        public UsbCamera(Action<Frame> frame, Action<CameraState, string> state)
        {
            onFrame = frame; onState = state;
            parser = new FrameParser(f =>
            {
                frames++;
                Interlocked.Exchange(ref lastFrameTicks, DateTime.UtcNow.Ticks);
                if (running) onFrame(f);
            });
            worker = new Thread(Run) { IsBackground = true, Name = "usb-camera" };
            worker.Start();
        }
        public void Dispose() { running = false; worker.Join(3000); }

        public string Report()
        {
            lock (log) return "Frames: " + frames + "\r\nRejected: " + parser.Rejected + "\r\nLast frame: " + parser.LastSizes
                + "\r\nWindows driver: " + DriverName() + "\r\n" + log;
        }
        void Note(string s) { lock (log) if (log.Length < 8000) log.Append(s).Append("\r\n"); }

        void Run()
        {
            while (running)
            {
                try
                {
                    string path = FindDevice();
                    if (path == null && IsPluggedIn()) throw new NeedsDriverException(); // there, but its driver did not start
                    if (path == null) { BatteryPercent = -1; chargingOnly = false; onState(CameraState.Searching, "Plug in the FLIR One and switch it on"); }
                    else Session(path);
                }
                catch (NeedsDriverException) { onState(CameraState.NeedsDriver, "Camera found, but Windows needs the libusbK driver for it"); }
                catch (DllNotFoundException) { onState(CameraState.NeedsDriver, "Camera found, but the libusbK driver is not fully installed"); }
                catch (Exception e)
                {
                    Note("Error: " + e.Message);
                    if (running) onState(CameraState.Error, "Camera error: " + e.Message);
                }
                for (int i = 0; i < 10 && running; i++) Thread.Sleep(100);
            }
        }

        sealed class NeedsDriverException : Exception { }
        sealed class Interface { public IntPtr Handle; public byte Number; public List<byte> Settings = new List<byte>(); }

        // A camera that is switched off still connects, answers and accepts the start request, but only charges and sends no frames.
        const string SwitchOn = "The camera is connected but looks switched off. Press its power button";
        volatile bool chargingOnly;

        void Session(string path)
        {
            using (SafeFileHandle file = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000080, IntPtr.Zero))
            {
                if (!DriverIsRight()) throw new NeedsDriverException();
                if (file.IsInvalid)
                {
                    int e = Marshal.GetLastWin32Error();
                    if (e == 5 || e == 32) throw new Exception("another program is using it");
                    throw new Win32Exception(e);
                }
                IntPtr first;
                if (!UsbK_Initialize(file, out first))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                if (!chargingOnly) onState(CameraState.Starting, "Starting camera\u2026"); // otherwise leave the power button message up
                List<Interface> all = new List<Interface>();
                List<Thread> readers = new List<Thread>();
                bool[] stop = { false };
                Exception[] failure = { null };
                Dictionary<byte, IntPtr> pipes = new Dictionary<byte, IntPtr>();
                try
                {
                    all.Add(Describe(first, pipes));
                    IntPtr next;
                    for (byte i = 0; UsbK_GetAssociatedInterface(first, i, out next); i++) all.Add(Describe(next, pipes));
                    if (!pipes.ContainsKey(0x85))
                        throw new Exception("no video channel found. The driver must be set for the whole camera, not one part of it");
                    // The driver lists the endpoints under setting 0 and remembers the setting between programs, so put it there first.
                    for (int i = 1; i < all.Count; i++)
                        if (!UsbK_SetCurrentAlternateSetting(all[i].Handle, 0)) Note("Setting 0 on interface " + all[i].Number + ": error " + Marshal.GetLastWin32Error());
                    Toggle(all, 2, false); Toggle(all, 1, false);
                    Toggle(all, 1, true); Toggle(all, 2, true);
                    parser.Reset();
                    Interlocked.Exchange(ref lastFrameTicks, DateTime.UtcNow.Ticks);
                    int framesBefore = frames;
                    foreach (byte id in new byte[] { 0x81, 0x83, 0x85 })
                    {
                        IntPtr h;
                        if (!pipes.TryGetValue(id, out h)) continue;
                        uint timeout = 500;
                        UsbK_SetPipePolicy(h, id, 3, 4, ref timeout); // PIPE_TRANSFER_TIMEOUT
                        byte pipe = id;
                        Thread t = new Thread(() => Read(h, pipe, stop, failure)) { IsBackground = true, Name = "usb-ep" + (id & 15) };
                        readers.Add(t);
                        t.Start();
                    }
                    bool streaming = false;
                    while (running && failure[0] == null)
                    {
                        Thread.Sleep(100);
                        if (!streaming && frames != framesBefore) { streaming = true; chargingOnly = false; onState(CameraState.Streaming, ""); }
                        if (DateTime.UtcNow.Ticks - Interlocked.Read(ref lastFrameTicks) > TimeSpan.FromSeconds(6).Ticks)
                        {
                            if (streaming || !chargingOnly) throw new Exception("no picture. Check that the camera is switched on");
                            Note("No frames: camera reports charging only");
                            onState(CameraState.Starting, SwitchOn);
                            return;
                        }
                    }
                    if (running && failure[0] != null) throw failure[0];
                }
                finally
                {
                    stop[0] = true;
                    foreach (KeyValuePair<byte, IntPtr> p in pipes) if (p.Key > 0x80) UsbK_AbortPipe(p.Value, p.Key);
                    foreach (Thread t in readers) t.Join();
                    Toggle(all, 2, false); Toggle(all, 1, false);
                    for (int i = 1; i < all.Count; i++) UsbK_Free(all[i].Handle);
                    UsbK_Free(first);
                }
            }
        }

        void Read(IntPtr h, byte pipe, bool[] stop, Exception[] failure)
        {
            byte[] chunk = new byte[pipe == 0x85 ? 131072 : 16384];
            while (!Volatile.Read(ref stop[0]))
            {
                uint got;
                if (!UsbK_ReadPipe(h, pipe, chunk, (uint)chunk.Length, out got, IntPtr.Zero))
                {
                    int e = Marshal.GetLastWin32Error();
                    if (Volatile.Read(ref stop[0])) return;
                    if (e == 121 || e == 995 || e == 1460) continue; // timed out: nothing to read just now
                    Note("Channel " + (pipe & 15) + " read error " + e);
                    if (pipe == 0x85) { failure[0] = new Exception("connection lost"); return; }
                    if (!UsbK_ResetPipe(h, pipe)) return; // side channels are not essential
                    Thread.Sleep(200);
                    continue;
                }
                if (got == 0) continue;
                if (pipe == 0x85)
                {
                    try { parser.Feed(chunk, (int)got); }
                    catch (Exception e) { failure[0] = e; return; }
                    continue;
                }
                string s = Encoding.UTF8.GetString(chunk, 0, (int)got);
                Match m = Battery.Match(s);
                if (m.Success) BatteryPercent = int.Parse(m.Groups[1].Value);
                if (s.Contains("\"stateManagedBatteryChargingOnly\"")) chargingOnly = true;
                else if (s.Contains("\"chargingState\"")) chargingOnly = false;
                if (!s.Contains("batteryVoltageUpdate"))
                    Note("Ch" + (pipe & 15) + ": " + Regex.Replace(s.Substring(0, Math.Min(300, s.Length)), "[^\\x20-\\x7e]+", " ").Trim());
            }
        }

        Interface Describe(IntPtr h, Dictionary<byte, IntPtr> pipes)
        {
            Interface r = new Interface { Handle = h };
            for (byte alt = 0; alt < 8; alt++)
            {
                InterfaceDescriptor d;
                if (!UsbK_QueryInterfaceSettings(h, alt, out d)) break;
                r.Number = d.InterfaceNumber;
                r.Settings.Add(d.AlternateSetting);
                StringBuilder s = new StringBuilder("Interface " + d.InterfaceNumber + "/" + d.AlternateSetting + ":");
                for (byte p = 0; p < d.NumEndpoints; p++)
                {
                    PipeInformation info;
                    if (!UsbK_QueryPipe(h, d.AlternateSetting, p, out info)) continue; // by number: the camera lists setting 1 before 0
                    s.Append(" ").Append(info.PipeId.ToString("X2"));
                    if (!pipes.ContainsKey(info.PipeId)) pipes[info.PipeId] = h;
                }
                Note(s.ToString());
            }
            return r;
        }

        /// <summary>Alternate setting 1 starts a channel, 0 stops it. Sent as a plain request so that Windows keeps the endpoints open.</summary>
        void Toggle(List<Interface> all, byte number, bool on)
        {
            byte alt = (byte)(on ? 1 : 0);
            Interface f = all.Find(i => i.Number == number);
            if (all.Count == 0) return;
            // The Android version sends two spare bytes with the frame channel's request. Here they must be left out:
            // with them Windows reports success but the camera never starts that channel.
            uint sent;
            SetupPacket p = new SetupPacket { RequestType = 1, Request = 11, Value = alt, Index = number, Length = 0 };
            bool ok = UsbK_ControlTransfer(f != null ? f.Handle : all[0].Handle, p, null, 0, out sent, IntPtr.Zero);
            int e = ok ? 0 : Marshal.GetLastWin32Error();
            if (on || !ok) Note((on ? "Start" : "Stop") + " channel " + number + ": " + (ok ? "ok" : "error " + e));
        }

        // ---- finding the camera and its driver
        static string FindDevice()
        {
            Guid usb = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED"); // every USB device, whatever its driver
            IntPtr set = SetupDiGetClassDevs(ref usb, null, IntPtr.Zero, 0x12);
            if (set == new IntPtr(-1)) return null;
            try
            {
                InterfaceData d = new InterfaceData { Size = Marshal.SizeOf(typeof(InterfaceData)) };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref usb, i, ref d); i++)
                {
                    int need;
                    SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr mem = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(mem, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref d, mem, need, out need, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(mem.ToInt64() + 4));
                        if (path != null && path.ToLowerInvariant().Contains(HardwareId)) return path;
                    }
                    finally { Marshal.FreeHGlobal(mem); }
                }
                return null;
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        /// <summary>True if the camera is plugged in, even when Windows has no working driver for it.</summary>
        static bool IsPluggedIn()
        {
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero, 0x06); // present, all classes
            if (set == new IntPtr(-1)) return false;
            try
            {
                DeviceInfo d = new DeviceInfo { Size = Marshal.SizeOf(typeof(DeviceInfo)) };
                StringBuilder id = new StringBuilder(512);
                for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref d); i++)
                    if (SetupDiGetDeviceInstanceId(set, ref d, id, id.Capacity, IntPtr.Zero) && id.ToString().ToLowerInvariant().Contains(HardwareId + "\\")) return true;
                return false;
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        static string DriverName()
        {
            string found = "camera never connected";
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Enum\\USB\\" + HardwareId))
                    if (k != null) foreach (string n in k.GetSubKeyNames())
                        using (RegistryKey d = k.OpenSubKey(n))
                        {
                            string s = d.GetValue("Service") as string;
                            found = string.IsNullOrEmpty(s) ? "none" : s;
                            if (found.Equals("libusbK", StringComparison.OrdinalIgnoreCase)) return found;
                        }
            }
            catch (System.Security.SecurityException) { return "unknown"; }
            return found;
        }
        static bool DriverIsRight() { return DriverName().Equals("libusbK", StringComparison.OrdinalIgnoreCase); }

        // ---- Windows
        [StructLayout(LayoutKind.Sequential)] struct DeviceInfo { public int Size; public Guid Class; public int Instance; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct InterfaceDescriptor
        { public byte Length, DescriptorType, InterfaceNumber, AlternateSetting, NumEndpoints, Class, SubClass, Protocol, Name; }
        [StructLayout(LayoutKind.Sequential)] struct PipeInformation { public int PipeType; public byte PipeId; public ushort MaximumPacketSize; public byte Interval; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct SetupPacket { public byte RequestType, Request; public ushort Value, Index, Length; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("libusbK.dll", SetLastError = true)] static extern bool UsbK_Initialize(SafeFileHandle file, out IntPtr handle);
        [DllImport("libusbK.dll")] static extern bool UsbK_Free(IntPtr handle);
        [DllImport("libusbK.dll", SetLastError = true)] static extern bool UsbK_GetAssociatedInterface(IntPtr handle, byte index, out IntPtr associated);
        [DllImport("libusbK.dll", SetLastError = true)] static extern bool UsbK_QueryInterfaceSettings(IntPtr handle, byte alt, out InterfaceDescriptor d);
        [DllImport("libusbK.dll", SetLastError = true)] static extern bool UsbK_QueryPipe(IntPtr handle, byte alt, byte index, out PipeInformation info);
        [DllImport("libusbK.dll", SetLastError = true)] static extern bool UsbK_SetCurrentAlternateSetting(IntPtr handle, byte alt);
        [DllImport("libusbK.dll", SetLastError = true)] static extern bool UsbK_ControlTransfer(IntPtr handle, SetupPacket p, byte[] data, uint length, out uint sent, IntPtr overlapped);
        [DllImport("libusbK.dll", SetLastError = true)] static extern bool UsbK_SetPipePolicy(IntPtr handle, byte pipe, uint policy, uint length, ref uint value);
        [DllImport("libusbK.dll", SetLastError = true)] static extern bool UsbK_ReadPipe(IntPtr handle, byte pipe, byte[] data, uint length, out uint got, IntPtr overlapped);
        [DllImport("libusbK.dll")] static extern bool UsbK_AbortPipe(IntPtr handle, byte pipe);
        [DllImport("libusbK.dll")] static extern bool UsbK_ResetPipe(IntPtr handle, byte pipe);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid cls, string enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid cls, uint index, ref InterfaceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int required, IntPtr info);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(IntPtr cls, string enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DeviceInfo d);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref DeviceInfo d, StringBuilder id, int size, IntPtr required);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
