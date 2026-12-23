using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Padline
{
    // Padline.exe --selftest log.txt file1 file2 ...
    // Silent: device output is tested at zero volume. The microphone is not opened.
    static class SelfTest
    {
        static readonly StringBuilder log = new StringBuilder();
        static int failures;

        static void Check(string name, bool ok, string detail = "")
        {
            if (!ok) failures++;
            log.AppendLine((ok ? "PASS " : "FAIL ") + name + (detail == "" ? "" : " | " + detail));
        }

        static Clip Decode(string path)
        {
            var clip = new Clip { Path = path };
            clip.Start();
            for (int i = 0; i < 1000 && !clip.Complete; i++) Thread.Sleep(10);
            return clip;
        }

        // Plays a file through the microphone effect channel named by PADLINE_MIX, for apo/test.cpp.
        public static int Inject(string file)
        {
            var clip = Decode(file);
            var o = new MicEffect();
            o.Start();
            Thread.Sleep(1000);
            o.Add(new Voice { SoundId = "a", Clip = clip, Gain = 1 });
            Thread.Sleep(3500);
            o.Stop();
            return o.Error == null ? 0 : 1;
        }

        public static int Run(string logPath, string[] files)
        {
            string folder = Path.Combine(Path.GetTempPath(), "padline-test-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("PADLINE_DATA", folder); // never touch the real library
            try { Tests(files); }
            catch (Exception e) { Check("no exception", false, e.ToString()); }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            log.AppendLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
            File.WriteAllText(logPath, log.ToString());
            return failures;
        }

        static void Tests(string[] files)
        {
            Clip good = null;
            foreach (var f in files)
            {
                var c = Decode(f);
                float peak = 0;
                for (int i = 0; i < c.Length; i++) peak = Math.Max(peak, Math.Abs(c.Sample(i)));
                Check("decode " + Path.GetFileName(f), c.Error == null && c.Length > 0 && peak > 0.001f,
                    c.Error != null ? c.Error.Message : c.Seconds.ToString("0.00") + " s, peak " + peak.ToString("0.00"));
                if (c.Error == null && good == null) good = c;
            }
            Check("missing file is reported", Decode("Z:\\no\\such.mp3").Error != null);
            string junk = Path.GetTempFileName();
            File.WriteAllText(junk, "not audio");
            Check("damaged file is reported", Decode(junk).Error != null);
            File.Delete(junk);

            if (good != null)
            {
                var o = new Output("none", null);
                var buffer = new float[960];
                for (int k = 0; k < 8; k++) o.Add(new Voice { SoundId = "a", Clip = good, Gain = 2 });
                float max = 0;
                int rounds = 0;
                var progress = new Dictionary<string, double>();
                do
                {
                    o.Fill(buffer, 960);
                    max = Math.Max(max, buffer.Max(x => Math.Abs(x)));
                    progress.Clear();
                    o.Snapshot(progress);
                    rounds++;
                } while (progress.Count > 0 && rounds < 1000000);
                Check("mix never exceeds full scale", max > 0 && max <= 1, "peak " + max);
                Check("sound ends at its length", Math.Abs(rounds - Math.Ceiling(good.Length / 960.0)) <= 1);
                o.Add(new Voice { SoundId = "a", Clip = good, Gain = 1 });
                o.Fill(buffer, 960);
                o.StopVoices("a");
                o.Fill(buffer, 960);
                Check("stop fades to silence", Math.Abs(buffer[959]) < 0.01f);
                o.Fill(buffer, 960);
                Check("silent after stop", buffer.All(x => x == 0));
            }

            var ring = new MicBuffer();
            var voice = Enumerable.Repeat(0.25f, 960).ToArray();
            for (int k = 0; k < 4; k++) ring.Write(voice, 960);
            var mic = new Output("none", ring);
            var mixed = new float[960];
            mic.Fill(mixed, 960);
            Check("voice reaches the cable mix", mixed.All(x => Math.Abs(x - 0.25f) < 1e-5));

            foreach (var d in Devices.List(Devices.Render)) log.AppendLine("render  " + d.Name + (d.IsCable ? " [cable]" : ""));
            foreach (var d in Devices.List(Devices.Capture)) log.AppendLine("capture " + d.Name + (d.IsCable ? " [cable]" : ""));
            var speakers = Devices.Pick(Devices.Render, null);
            if (speakers != null && good != null)
            {
                var o = new Output(speakers.Id, null) { Volume = 0 };
                o.Start();
                for (int i = 0; i < 200 && !o.Running; i++) Thread.Sleep(10);
                var v = new Voice { SoundId = "a", Clip = good, Gain = 1 };
                o.Add(v);
                Thread.Sleep(500);
                double played = v.Position / 2.0 / Clip.Rate;
                Check("real device plays in real time", o.Running && played > Math.Min(0.35, good.Seconds - 0.1) && played < 0.8, played.ToString("0.00") + " s in 0.5 s " + o.Error);
                o.Stop();
            }

            foreach (bool isLight in new[] { false, true })
                foreach (var accent in Theme.Accents)
                {
                    var c = Theme.Colors(isLight, accent);
                    double text = Math.Min(Theme.Contrast(c["Ink"], c["Hover"]), Theme.Contrast(c["Ink"], c["Base"]));
                    double small = new[] { "Base", "Side", "Raised", "Hover" }.Min(b => Math.Min(Theme.Contrast(c["Muted"], c[b]), Theme.Contrast(c["Accent"], c[b])));
                    double other = Math.Min(Theme.Contrast(c["OnAccent"], c["Accent"]), Theme.Contrast(c["Danger"], c["Hover"]));
                    Check("contrast " + (isLight ? "light " : "dark ") + accent, text >= 7 && small >= 4.5 && other >= 4.5,
                        text.ToString("0.0") + " " + small.ToString("0.0") + " " + other.ToString("0.0"));
                }

            string dir = Settings.Folder, renamed;
            Directory.CreateDirectory(dir);
            string one = Path.Combine(dir, "one.wav"), two = Path.Combine(dir, "two.wav");
            File.WriteAllText(one, "1"); File.WriteAllText(two, "2");
            Check("rename never overwrites", FileNames.Rename(one, "two", out renamed) != null && renamed == one && File.ReadAllText(two) == "2");
            Check("bad file names are refused", FileNames.Rename(one, "a/b", out renamed) != null && FileNames.Rename(one, "..", out renamed) != null && File.Exists(one));
            Check("rename keeps the extension", FileNames.Rename(one, "Мій звук v1.2", out renamed) == null && Path.GetFileName(renamed) == "Мій звук v1.2.wav" && File.Exists(renamed) && !File.Exists(one));
            Check("rename can change only the case", FileNames.Rename(two, "TWO", out renamed) == null && File.Exists(renamed));
            Check("missing file cannot be renamed", FileNames.Rename(one, "x", out renamed) != null);
            using (File.OpenRead(renamed = Path.Combine(dir, "TWO.wav"))) { string r2; Check("file in use is reported", FileNames.Rename(renamed, "busy", out r2) != null && r2 == renamed); }

            var s = new Settings();
            s.Sounds.Add(new Sound { Name = "Тест", Path = "x.mp3", Hotkey = new Hotkey { Modifiers = 3, Key = 0x70 } });
            s.Categories.Add("Меми");
            s.Save();
            s.Save();
            var r = Settings.Load();
            Check("library survives saving", r.Sounds.Count == 1 && r.Sounds[0].Name == "Тест" && r.Sounds[0].Hotkey.ToString() == "Ctrl+Alt+F1" && r.Categories[0] == "Меми");
        }
    }
}
