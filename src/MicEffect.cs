using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Padline
{
    // Sends the mix to the Padline microphone effect (apo/PadlineApo.cpp) instead of a device.
    // The layout of the shared file is described in apo/Apo.h.
    class MicEffect : Output
    {
        const int RingFrames = 32768, RingOffset = 64, Block = 480;
        const int Bytes = RingOffset + RingFrames * 8;
        const string Key = @"SOFTWARE\Padline";
        const string Capture = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\";
        const string Clsid = "{6B0D5F52-3C1E-4F0B-9D57-2A84E17C90B6}";

        [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);

        static string FilePath
        {
            get
            {
                return Environment.GetEnvironmentVariable("PADLINE_MIX")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Padline", "mix.bin");
            }
        }

        public static bool Installed { get { return File.Exists(FilePath) && MicrophoneName != null; } }

        // Written by install.ps1. A driver update can wipe the effect, so the microphone itself is checked too.
        static string Endpoint
        {
            get
            {
                using (var k = Registry.LocalMachine.OpenSubKey(Key))
                {
                    var id = k == null ? null : k.GetValue("EndpointId") as string;
                    var values = k == null ? null : k.GetValue("Values") as string[];
                    if (id == null || values == null || values.Length == 0) return null;
                    using (var fx = Registry.LocalMachine.OpenSubKey(Capture + id + "\\FxProperties"))
                        return fx != null && string.Equals(fx.GetValue(values[0]) as string, Clsid, StringComparison.OrdinalIgnoreCase) ? id : null;
                }
            }
        }

        public static string MicrophoneName
        {
            get
            {
                if (Endpoint == null) return null;
                using (var k = Registry.LocalMachine.OpenSubKey(Key)) return k.GetValue("Microphone") as string;
            }
        }

        // Device ids look like {0.0.1.00000000}.{guid}; the registry uses only the guid.
        static string Guid(Device d) { return d.Id.Substring(d.Id.LastIndexOf('.') + 1); }
        public static bool IsOn(Device d) { return string.Equals(Endpoint, Guid(d), StringComparison.OrdinalIgnoreCase); }

        // Runs install.ps1 as administrator. Returns an error or null.
        public static string Install(string script, Device device)
        {
            var start = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" "
                + (device == null ? "-Uninstall" : "-Install -EndpointId \"" + Guid(device) + "\""))
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            int code;
            try
            {
                using (var p = System.Diagnostics.Process.Start(start)) { p.WaitForExit(); code = p.ExitCode; }
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                return e.NativeErrorCode == 1223 ? L.T("uacDeclined") : e.Message;
            }
            if (code == 2) return L.T("slotsTaken");
            if (code == 3) return L.T("noEffects");
            if (code != 0) return L.T("installError");
            return device == null || Loaded(device) ? null : L.T("notLoaded");
        }

        // Opens the microphone for a moment; the effect counts the blocks it processes. The voice is discarded.
        static bool Loaded(Device device)
        {
            long before = Heartbeat();
            var input = new Input(device.Id, new MicBuffer());
            input.Start();
            try
            {
                for (int i = 0; i < 50; i++) { Thread.Sleep(100); if (Heartbeat() != before) return true; }
                return false;
            }
            finally { input.Stop(); }
        }

        static long Heartbeat()
        {
            using (var f = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var b = new byte[24];
                return f.Read(b, 0, 24) == 24 ? BitConverter.ToInt64(b, 16) : 0;
            }
        }

        public MicEffect() : base(null, null) { }

        protected override void Loop()
        {
            timeBeginPeriod(1);
            try
            {
                using (var stream = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                using (var file = MemoryMappedFile.CreateFromFile(stream, null, Bytes, MemoryMappedFileAccess.ReadWrite, null, HandleInheritability.None, true))
                using (var view = file.CreateViewAccessor(0, Bytes))
                {
                    var buffer = new float[Block * 2];
                    long position = (Math.Max(0, view.ReadInt64(8)) / Block + 1) * Block % (1L << 60);
                    long done = 0;
                    var clock = Stopwatch.StartNew();
                    Running = true;
                    while (!Quit.WaitOne(4))
                    {
                        long due = (long)(clock.Elapsed.TotalSeconds * Padline.Clip.Rate) + Block;
                        if (due - done > Padline.Clip.Rate / 5) done = due - Block; // the computer was asleep or stalled
                        while (done + Block <= due)
                        {
                            Fill(buffer, buffer.Length);
                            Write(view, position, buffer);
                            position += Block;
                            done += Block;
                            Thread.MemoryBarrier();
                            view.Write(8, position); // published only after the samples
                        }
                    }
                }
            }
            catch (Exception e) { Error = e.Message; }
            finally
            {
                Running = false;
                Disconnected();
                timeEndPeriod(1);
            }
        }

        static void Write(MemoryMappedViewAccessor view, long position, float[] buffer)
        {
            int start = (int)(position % RingFrames);
            int first = Math.Min(Block, RingFrames - start);
            view.WriteArray(RingOffset + start * 8L, buffer, 0, first * 2);
            if (first < Block) view.WriteArray(RingOffset, buffer, first * 2, (Block - first) * 2);
        }
    }
}
