using System;
using System.Collections.Generic;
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
        const string CallMode = "{98951333-B9CD-48B1-A0A3-FF40682D73F7}";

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

        // Versions before 0.1.1 connected the effect only for normal mode, not for calls.
        public static bool IsOutdated(Device d)
        {
            using (var fx = Registry.LocalMachine.OpenSubKey(Capture + Guid(d) + "\\FxProperties"))
            using (var k = Registry.LocalMachine.OpenSubKey(Key))
            {
                var values = k == null ? null : k.GetValue("Values") as string[];
                if (fx == null || values == null || values.Length < 2) return false;
                var modes = fx.GetValue(values[1]) as string[];
                return modes == null || Array.FindIndex(modes, m => m.Equals(CallMode, StringComparison.OrdinalIgnoreCase)) < 0;
            }
        }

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
            return null;
        }

        // Plays a quiet tone into the effect and listens for it in the microphone, in both ways apps open it.
        // Returns the part of the tone that arrived, about 1 when all is well, and 0 when it was not heard.
        // The recording is measured in memory and discarded.
        static double Hear(Device device, bool calls)
        {
            const float level = 0.05f;
            var heard = new List<float>();
            var input = new Input(device.Id, new MicBuffer(), calls) { Heard = (data, n) => { lock (heard) for (int i = 0; i < n; i += 2) heard.Add(data[i]); } };
            var effect = new MicEffect { tone = level };
            input.Start();
            try
            {
                for (int i = 0; i < 30 && !input.Running; i++) Thread.Sleep(100);
                if (!input.Running) throw new InvalidOperationException(L.T("micClosed") + " " + input.Error);
                Thread.Sleep(600);
                lock (heard) heard.Clear();
                Thread.Sleep(500);
                double before;
                lock (heard) { before = ToneLevel(heard); }
                effect.Start();
                Thread.Sleep(500);
                lock (heard) heard.Clear();
                Thread.Sleep(500);
                double with;
                lock (heard) with = ToneLevel(heard);
                return with > level * 0.05 && with > before * 4 ? with / level : 0;
            }
            finally { effect.Stop(); input.Stop(); }
        }

        // Level of 1 kHz, averaged over 50 ms pieces so that a short gap does not spoil it.
        public static double ToneLevel(List<float> x)
        {
            const int piece = 2400;
            double sum = 0;
            int pieces = x.Count / piece;
            for (int p = 0; p < pieces; p++)
            {
                double re = 0, im = 0;
                for (int i = 0; i < piece; i++)
                {
                    double a = 2 * Math.PI * 1000 * i / Padline.Clip.Rate;
                    re += x[p * piece + i] * Math.Cos(a); im += x[p * piece + i] * Math.Sin(a);
                }
                sum += 2 * Math.Sqrt(re * re + im * im) / piece;
            }
            return pieces == 0 ? 0 : sum / pieces;
        }

        // Returns a message for the person; ok tells whether sounds reach apps in both modes.
        public static string Test(Device device, out bool ok, out string report)
        {
            double normal = 0, calls = 0;
            string error = null;
            try { normal = Hear(device, false); calls = Hear(device, true); }
            catch (Exception e) { error = e.Message; }
            ok = error == null && normal > 0 && calls > 0;
            report = "Padline " + typeof(MicEffect).Assembly.GetName().Version + ", Windows " + WindowsBuild()
                + "\r\n" + device.Name
                + "\r\nnormal " + normal.ToString("P0") + ", calls " + calls.ToString("P0") + (error == null ? "" : ", error: " + error)
                + "\r\n" + EffectValues(device);
            if (error != null) return error;
            return L.T(ok ? "testOk" : normal > 0 ? "testCallsFail" : calls > 0 ? "testNormalFail" : "notLoaded");
        }

        static string WindowsBuild()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                return k == null ? "?" : k.GetValue("DisplayVersion") + " " + k.GetValue("CurrentBuild") + "." + k.GetValue("UBR");
        }

        static string EffectValues(Device device)
        {
            using (var fx = Registry.LocalMachine.OpenSubKey(Capture + Guid(device) + "\\FxProperties"))
            {
                if (fx == null) return "no FxProperties";
                var lines = new List<string>();
                foreach (var name in fx.GetValueNames())
                {
                    var v = fx.GetValue(name);
                    var many = v as string[];
                    if (many != null || v is string || v is int) lines.Add(name + " = " + (many == null ? v.ToString() : string.Join(" ", many)));
                }
                return string.Join("\r\n", lines);
            }
        }

        float tone;
        long toneFrame;

        public override void Fill(float[] buffer, int samples)
        {
            base.Fill(buffer, samples);
            if (tone == 0) return;
            for (int i = 0; i < samples; i += 2, toneFrame++)
                buffer[i] = buffer[i + 1] = tone * (float)Math.Sin(2 * Math.PI * 1000 * toneFrame / Padline.Clip.Rate);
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
