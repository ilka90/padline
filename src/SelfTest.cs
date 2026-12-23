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

        static bool Near(double a, double b) { return Math.Abs(a - b) < 1e-6; }

        static Clip Decode(string path, double from = 0, double to = 0)
        {
            var clip = new Clip { Path = path, From = from, To = to };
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
                double third = good.Seconds / 3;
                var part = Decode(good.Path, third, 2 * third);
                int first = Clip.Frames(third) * 2, length = Clip.Frames(2 * third) * 2 - first;
                bool same = part.Length == length;
                for (int i = 1000; same && i < length - 1000; i++) same = part.Sample(i) == good.Sample(first + i);
                Check("trim keeps exactly the chosen part", same, part.Length + " of " + length);
                Check("trim starts and ends in silence", part.Length > 0 && part.Sample(0) == 0 && part.Sample(part.Length - 1) == 0);
                var tail = Decode(good.Path, third);
                Check("trim of the start keeps the end", tail.Length == good.Length - first && tail.Sample(tail.Length - 1) == good.Sample(good.Length - 1));
                Check("trim outside the file is reported", Decode(good.Path, good.Seconds + 5).Error != null);
                var peaks = good.Peaks();
                Check("wave picture covers the sound", peaks.Length == (good.Length + 127) / 128 && peaks.Max() <= 1 && peaks.Max() > 0.001f);
                var listen = new Output("none", null);
                var piece = new Voice { SoundId = "p", Clip = good, Gain = 1, Position = first, End = first + 1500 };
                listen.Add(piece);
                var heard = new float[960];
                listen.Fill(heard, 960);
                listen.Fill(heard, 960);
                Check("listening stops at the chosen end", piece.Position == piece.End && heard.Skip(540).All(x => x == 0));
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

            var wave = new WaveView(new float[75000], 100, 0, 100);
            Theme.Apply(wave.Resources, "dark", "teal");
            wave.Measure(new System.Windows.Size(1020, 150));
            wave.Arrange(new System.Windows.Rect(0, 0, 1020, 150)); // 10 points for every second, 10 at each side
            double clicked = -1;
            wave.Clicked += x => clicked = x;
            bool left = wave.Press(14); wave.Drag(214);
            bool right = wave.Press(1008); wave.Drag(808);
            Check("dragging moves both edges", left && right && Near(wave.From, 20) && Near(wave.To, 80), wave.From + " " + wave.To);
            Check("click on the wave gives its time", !wave.Press(510) && Near(clicked, 50));
            wave.Press(210); wave.Drag(5000);
            Check("edges cannot cross", wave.From < wave.To && Near(wave.To - wave.From, WaveView.Shortest));
            wave.Drag(-5000);
            Check("edge stays inside the sound", wave.From == 0);
            wave.SetFrom(30); wave.Zoom(0.1, wave.From);
            Check("zoom keeps the edge in place and is finer", wave.Press(310) && Near(wave.From, 30));
            wave.Drag(320);
            Check("dragging is precise when zoomed", Near(wave.From, 30.1), wave.From.ToString());
            double t;
            Check("times are written and read", WaveView.Format(83.456) == "1:23.46" && WaveView.TryParse("1:23.4", out t) && Math.Abs(t - 83.4) < 1e-9
                && WaveView.TryParse("83,4", out t) && Math.Abs(t - 83.4) < 1e-9 && !WaveView.TryParse("abc", out t) && !WaveView.TryParse("-1", out t) && !WaveView.TryParse("1:2:3", out t));
            var s = new Settings();
            s.Sounds.Add(new Sound { Name = "Тест", Path = "x.mp3", Seconds = 9, From = 1.5, To = 4, Hotkey = new Hotkey { Modifiers = 3, Key = 0x70 } });
            s.Categories.Add("Меми");
            s.Save();
            s.Save();
            var r = Settings.Load();
            Check("library survives saving", r.Sounds.Count == 1 && r.Sounds[0].Name == "Тест" && r.Sounds[0].From == 1.5 && r.Sounds[0].Length == 2.5 && r.Sounds[0].Hotkey.ToString() == "Ctrl+Alt+F1" && r.Categories[0] == "Меми");
        }
    }
}
