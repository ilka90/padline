using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Padline
{
    class Device
    {
        public string Id, Name;
        // The virtual cable must never be used as the microphone or headphones: that would feed back.
        public bool IsCable
        {
            get
            {
                return Name.IndexOf("VB-Audio", StringComparison.OrdinalIgnoreCase) >= 0
                    || Name.StartsWith("CABLE ", StringComparison.OrdinalIgnoreCase);
            }
        }
        public override string ToString() { return Name; }
    }

    static class Devices
    {
        public const int Render = 0, Capture = 1;

        public static List<Device> List(int flow)
        {
            var result = new List<Device>();
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            IMMDeviceCollection all;
            enumerator.EnumAudioEndpoints(flow, 1, out all);
            int count;
            all.GetCount(out count);
            for (int i = 0; i < count; i++)
            {
                IMMDevice d;
                all.Item(i, out d);
                result.Add(Describe(d));
            }
            return result;
        }

        static Device Describe(IMMDevice d)
        {
            string id;
            d.GetId(out id);
            IPropertyStore store;
            d.OpenPropertyStore(0, out store);
            var key = new PropertyKey { Id = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
            PropVariant v;
            store.GetValue(ref key, out v);
            string name = v.Type == 31 ? Marshal.PtrToStringUni(v.Pointer) : id;
            Native.PropVariantClear(ref v);
            return new Device { Id = id, Name = name };
        }

        // Chosen device if present, otherwise the Windows default, otherwise any non-cable device.
        public static Device Pick(int flow, string wantedId)
        {
            var usable = List(flow).Where(d => !d.IsCable).ToList();
            var wanted = usable.FirstOrDefault(d => d.Id == wantedId);
            if (wanted != null) return wanted;
            IMMDevice def;
            if (((IMMDeviceEnumerator)new MMDeviceEnumeratorClass()).GetDefaultAudioEndpoint(flow, 0, out def) == 0)
            {
                string id;
                def.GetId(out id);
                var match = usable.FirstOrDefault(d => d.Id == id);
                if (match != null) return match;
            }
            return usable.FirstOrDefault();
        }

        public static Device PickCable(string wantedId)
        {
            var all = List(Render);
            return all.FirstOrDefault(d => d.Id == wantedId)
                ?? all.FirstOrDefault(d => d.Name.StartsWith("CABLE Input", StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(d => d.IsCable);
        }

        public static IAudioClient Open(string id, bool calls, AutoResetEvent signal)
        {
            IMMDevice device;
            int hr = ((IMMDeviceEnumerator)new MMDeviceEnumeratorClass()).GetDevice(id, out device);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
            object o;
            var iid = typeof(IAudioClient).GUID;
            device.Activate(ref iid, 23, IntPtr.Zero, out o);
            var client = (IAudioClient)o;
            if (calls) ((IAudioClient2)o).SetClientProperties(new[] { 16, 0, 3, 0 }); // like Discord and other call apps
            var format = new WaveFormat
            {
                Tag = 3, Channels = 2, Rate = Clip.Rate, Bits = 32, BlockAlign = 8, BytesPerSecond = Clip.Rate * 8
            };
            // Event driven; Windows converts to the device's own format.
            client.Initialize(0, 0x00040000u | 0x80000000u | 0x08000000u, 300000, 0, ref format, IntPtr.Zero);
            client.SetEventHandle(signal.SafeWaitHandle.DangerousGetHandle());
            return client;
        }
    }

    // A sound decoded to 48 kHz stereo. Playback can start while decoding continues.
    class Clip
    {
        public const int Rate = 48000;
        public const int MaxSeconds = 20 * 60;
        const int BlockSamples = 1 << 16;
        public const int PeakFrames = 64;
        const int Fade = Rate / 200;  // 5 ms, so that a cut does not click
        int skip, keep = int.MaxValue; // frames
        readonly List<short[]> blocks = new List<short[]>();
        volatile int length;           // samples ready, both channels counted
        volatile bool complete;

        public string Path;
        public double From, To;        // the part to keep, in seconds; To 0 means until the end
        public Exception Error;
        public double Seconds;
        public event Action<Clip> Finished;

        public int Length { get { return length; } }
        public bool Complete { get { return complete; } }

        public void Start() { new Thread(Decode) { IsBackground = true, Name = "decode" }.Start(); }

        public static int Frames(double seconds) { return (int)Math.Round(seconds * Rate); }

        // Only call for index < Length.
        public float Sample(int index)
        {
            short[] block;
            lock (blocks) block = blocks[index / BlockSamples];
            return block[index % BlockSamples] / 32768f;
        }

        // Adds up to count samples into the buffer and returns how many were available.
        public int MixInto(float[] buffer, int count, int position, float gainFrom, float gainTo)
        {
            int available = Math.Min(count, length - position);
            int done = 0;
            while (done < available)
            {
                short[] block;
                lock (blocks) block = blocks[(position + done) / BlockSamples];
                int offset = (position + done) % BlockSamples;
                int n = Math.Min(available - done, BlockSamples - offset);
                for (int i = 0; i < n; i++)
                {
                    float gain = gainFrom + (gainTo - gainFrom) * (done + i) / count;
                    buffer[done + i] += block[offset + i] / 32768f * gain;
                }
                done += n;
            }
            return Math.Max(0, available);
        }

        void Append(IntPtr data, int samples)
        {
            int drop = Math.Min(skip, samples / 2);
            skip -= drop;
            samples = Math.Min(samples / 2 - drop, keep - length / 2) * 2;
            if (samples <= 0) return;
            var incoming = new short[samples];
            Marshal.Copy(data + drop * 4, incoming, 0, samples);
            FadeCuts(incoming, samples);
            int read = 0;
            while (read < samples)
            {
                int offset = length % BlockSamples;
                if (offset == 0) lock (blocks) blocks.Add(new short[BlockSamples]);
                int n = Math.Min(samples - read, BlockSamples - offset);
                Array.Copy(incoming, read, blocks[blocks.Count - 1], offset, n);
                read += n;
                length += n;
            }
        }

        void FadeCuts(short[] data, int samples)
        {
            for (int i = 0; i < samples; i++)
            {
                int frame = (length + i) / 2;
                int near = Math.Min(From > 0 ? frame : Fade, To > 0 ? keep - 1 - frame : Fade);
                if (near < Fade) data[i] = (short)(data[i] * near / Fade);
            }
        }

        // Loudest sample of every PeakFrames frames, for drawing. Call when complete.
        public float[] Peaks()
        {
            const int n = PeakFrames * 2;
            var result = new float[(length + n - 1) / n];
            for (int i = 0; i < length; i++)
            {
                float x = Math.Abs(blocks[i / BlockSamples][i % BlockSamples] / 32768f);
                if (x > result[i / n]) result[i / n] = x;
            }
            return result;
        }

        void Decode()
        {
            IMFSourceReader reader = null;
            try
            {
                if (!File.Exists(Path)) throw new FileNotFoundException(L.T("fileMissing"), Path);
                reader = OpenReader(Path);
                Seconds = Duration(reader);
                if (Seconds > MaxSeconds) throw new InvalidOperationException(L.T("tooLong"));
                skip = Frames(From);
                if (To > 0) keep = Math.Max(0, Frames(To) - skip);
                Seconds = To > 0 ? To - From : Math.Max(0, Seconds - From);
                while (true)
                {
                    int stream, flags;
                    long time;
                    IMFSample sample;
                    reader.ReadSample(0xFFFFFFFD, 0, out stream, out flags, out time, out sample);
                    if (sample != null)
                    {
                        IMFMediaBuffer buffer;
                        sample.ConvertToContiguousBuffer(out buffer);
                        IntPtr data;
                        int max, bytes;
                        buffer.Lock(out data, out max, out bytes);
                        try { Append(data, bytes / 4 * 2); }
                        finally { buffer.Unlock(); }
                        Marshal.ReleaseComObject(buffer);
                        Marshal.ReleaseComObject(sample);
                    }
                    if ((flags & 1) != 0) throw new InvalidDataException(L.T("badFile"));
                    if ((flags & 2) != 0 || length / 2 >= keep) break;
                    if (length > MaxSeconds * Rate * 2) throw new InvalidOperationException(L.T("tooLong"));
                }
                Seconds = length / 2.0 / Rate;
                if (length == 0) throw new InvalidDataException(L.T(From > 0 ? "trimGone" : "badFile"));
            }
            catch (COMException) { Error = new InvalidDataException(L.T("badFile")); }
            catch (Exception e) { Error = e; }
            finally
            {
                if (reader != null) Marshal.ReleaseComObject(reader);
                complete = true;
                var handler = Finished;
                if (handler != null) handler(this);
            }
        }

        public static double Measure(string path)
        {
            var reader = OpenReader(path);
            try { return Duration(reader); }
            finally { Marshal.ReleaseComObject(reader); }
        }

        static IMFSourceReader OpenReader(string path)
        {
            Native.MFStartup(0x20070, 1);
            IMFSourceReader reader;
            Native.MFCreateSourceReaderFromURL(path, IntPtr.Zero, out reader);
            reader.SetStreamSelection(0xFFFFFFFE, false);
            reader.SetStreamSelection(0xFFFFFFFD, true);
            IMFMediaType type;
            Native.MFCreateMediaType(out type);
            SetGuid(type, "48eba18e-f8c9-4687-bf11-0a74c9f96a8f", "73647561-0000-0010-8000-00AA00389B71"); // audio
            SetGuid(type, "f7e34c9a-42e8-4714-b74b-cb29d72c35e5", "00000001-0000-0010-8000-00AA00389B71"); // PCM
            SetInt(type, "37e48bf5-645e-4c5b-89de-ada9e29b696a", 2);
            SetInt(type, "5faeeae7-0290-4c31-9e8a-c534f68d9dba", Rate);
            SetInt(type, "f2deb57f-40fa-4764-aa33-ed4f2d1ff669", 16);
            SetInt(type, "322de230-9eeb-43bd-ab7a-ff412251541d", 4);
            SetInt(type, "1aab75c8-cfef-451c-ab95-ac034b8e1731", Rate * 4);
            reader.SetCurrentMediaType(0xFFFFFFFD, IntPtr.Zero, type);
            return reader;
        }

        static double Duration(IMFSourceReader reader)
        {
            var key = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
            PropVariant v;
            return reader.GetPresentationAttribute(0xFFFFFFFF, ref key, out v) == 0 ? v.Long / 1e7 : 0;
        }

        static void SetGuid(IMFMediaType t, string key, string value) { var k = new Guid(key); var v = new Guid(value); t.SetGUID(ref k, ref v); }
        static void SetInt(IMFMediaType t, string key, int value) { var k = new Guid(key); t.SetUINT32(ref k, value); }
    }

    class Voice
    {
        public string SoundId;
        public Clip Clip;
        public float Gain;
        public int Position, End = int.MaxValue; // samples
        public bool Stopping;
        float lastGain = -1;

        // Returns false when the voice has ended.
        public bool Mix(float[] buffer, int count, float master)
        {
            float target = Stopping ? 0 : Gain * master;
            float from = lastGain < 0 ? target : lastGain; // ramp changes to avoid clicks
            bool complete = Clip.Complete;
            Position += Clip.MixInto(buffer, Math.Max(0, Math.Min(count, End - Position)), Position, from, target);
            lastGain = target;
            return !Stopping && Position < End && !(complete && Position >= Clip.Length);
        }
    }

    // Microphone samples waiting to be mixed into the cable. Also absorbs clock drift.
    class MicBuffer
    {
        readonly float[] ring = new float[Clip.Rate * 2];
        const int Target = Clip.Rate * 2 * 30 / 1000, Limit = Clip.Rate * 2 * 120 / 1000;
        int read, count;
        bool primed;

        public void Clear() { lock (ring) { count = 0; primed = false; } }

        public void Write(float[] data, int n)
        {
            lock (ring)
            {
                for (int i = 0; i < n; i++) ring[(read + count + i) % ring.Length] = data[i];
                count += n;
                if (count > Limit) { read = (read + count - Target) % ring.Length; count = Target; }
            }
        }

        public void MixInto(float[] buffer, int n, float gain)
        {
            lock (ring)
            {
                if (!primed) { if (count < Target) return; primed = true; }
                int take = Math.Min(n, count);
                for (int i = 0; i < take; i++) buffer[i] += ring[(read + i) % ring.Length] * gain;
                read = (read + take) % ring.Length;
                count -= take;
                if (take < n) primed = false;
            }
        }
    }

    // Base for a device thread that reconnects by itself after an error.
    abstract class DeviceLoop
    {
        readonly Thread thread;
        protected readonly ManualResetEvent Quit = new ManualResetEvent(false);
        protected readonly string DeviceId;
        readonly bool calls;
        public volatile bool Running;
        public volatile string Error;

        protected DeviceLoop(string deviceId, bool calls = false)
        {
            this.calls = calls;
            DeviceId = deviceId;
            thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.Highest, Name = GetType().Name };
        }

        public void Start() { thread.Start(); }
        public void Stop() { Quit.Set(); thread.Join(2000); }

        protected virtual void Loop()
        {
            do
            {
                IAudioClient client = null;
                using (var signal = new AutoResetEvent(false))
                {
                    try
                    {
                        client = Devices.Open(DeviceId, calls, signal);
                        Prepare(client);
                        client.Start();
                        Running = true;
                        Error = null;
                        var waits = new WaitHandle[] { Quit, signal };
                        while (true)
                        {
                            int w = WaitHandle.WaitAny(waits, 2000);
                            if (w == 0) break;
                            Process(client); // after a timeout this throws if the device has gone
                        }
                    }
                    catch (Exception e) { Error = e.Message; }
                    Running = false;
                    Disconnected();
                    if (client != null)
                    {
                        try { client.Stop(); } catch (Exception) { }
                        Marshal.ReleaseComObject(client);
                    }
                }
            } while (!Quit.WaitOne(Error == null ? 0 : 1500));
        }

        protected static T Service<T>(IAudioClient client)
        {
            object o;
            var iid = typeof(T).GUID;
            client.GetService(ref iid, out o);
            return (T)o;
        }

        protected abstract void Prepare(IAudioClient client);
        protected abstract void Process(IAudioClient client);
        protected virtual void Disconnected() { }
    }

    class Output : DeviceLoop
    {
        readonly List<Voice> voices = new List<Voice>();
        readonly MicBuffer mic;
        IAudioRenderClient render;
        int size;
        float[] mix = new float[0];
        public volatile float Volume = 1, MicVolume = 1;

        public Output(string deviceId, MicBuffer mic) : base(deviceId) { this.mic = mic; }

        public void Add(Voice v) { lock (voices) voices.Add(v); }
        public void StopVoices(string soundId)
        {
            lock (voices) foreach (var v in voices) if (soundId == null || v.SoundId == soundId) v.Stopping = true;
        }

        public void Snapshot(Dictionary<string, double> progress)
        {
            lock (voices)
                foreach (var v in voices)
                    if (!v.Stopping)
                        progress[v.SoundId] = v.Clip.Seconds > 0 ? Math.Min(1, v.Position / 2.0 / Clip.Rate / v.Clip.Seconds) : 0;
        }

        // Separate from the device so that it can be tested without one.
        public virtual void Fill(float[] buffer, int samples)
        {
            Array.Clear(buffer, 0, samples);
            lock (voices) voices.RemoveAll(v => !v.Mix(buffer, samples, Volume));
            if (mic != null) mic.MixInto(buffer, samples, MicVolume);
            for (int i = 0; i < samples; i++) buffer[i] = Limit(buffer[i]);
        }

        // Clean up to 0.8, then bends smoothly towards 1 instead of clipping harshly.
        static float Limit(float x)
        {
            float a = Math.Abs(x);
            if (a <= 0.8f) return x;
            float over = (a - 0.8f) / 0.2f;
            return Math.Sign(x) * (0.8f + 0.2f * over / (1 + over));
        }

        protected override void Prepare(IAudioClient client)
        {
            render = Service<IAudioRenderClient>(client);
            client.GetBufferSize(out size);
            mix = new float[size * 2];
        }

        protected override void Process(IAudioClient client)
        {
            int padding;
            client.GetCurrentPadding(out padding);
            int frames = size - padding;
            if (frames <= 0) return;
            IntPtr data;
            render.GetBuffer(frames, out data);
            Fill(mix, frames * 2);
            Marshal.Copy(mix, 0, data, frames * 2);
            render.ReleaseBuffer(frames, 0);
        }

        protected override void Disconnected() { lock (voices) voices.Clear(); }
    }

    class Input : DeviceLoop
    {
        readonly MicBuffer target;
        IAudioCaptureClient capture;
        float[] data = new float[0];

        public Action<float[], int> Heard;

        public Input(string deviceId, MicBuffer target, bool calls = false) : base(deviceId, calls) { this.target = target; }

        protected override void Prepare(IAudioClient client) { capture = Service<IAudioCaptureClient>(client); }

        protected override void Process(IAudioClient client)
        {
            int next;
            capture.GetNextPacketSize(out next);
            while (next > 0)
            {
                IntPtr p;
                int frames, flags;
                long a, b;
                capture.GetBuffer(out p, out frames, out flags, out a, out b);
                if (data.Length < frames * 2) data = new float[frames * 2];
                if ((flags & 2) != 0) Array.Clear(data, 0, frames * 2); // silent packet
                else Marshal.Copy(p, data, 0, frames * 2);
                capture.ReleaseBuffer(frames);
                target.Write(data, frames * 2);
                if (Heard != null) Heard(data, frames * 2);
                capture.GetNextPacketSize(out next);
            }
        }

        protected override void Disconnected() { target.Clear(); }
    }

    class Engine : IDisposable
    {
        readonly Settings settings;
        readonly MicBuffer micBuffer = new MicBuffer();
        readonly Dictionary<string, Clip> cache = new Dictionary<string, Clip>();
        Output monitor, cable;
        Input mic;

        public event Action<Sound, string> Failed; // raised on a worker thread
        public Device CableDevice { get; private set; }
        public string EffectName { get; private set; } // microphone that has the Padline effect
        public bool MicActive { get { return mic != null && mic.Running; } }
        public bool CableActive { get { return cable != null && cable.Running; } }
        public bool MonitorActive { get { return monitor != null && monitor.Running; } }

        public Engine(Settings settings) { this.settings = settings; }

        public void Restart()
        {
            Dispose();
            var speakers = Devices.Pick(Devices.Render, settings.MonitorId);
            EffectName = MicEffect.Installed ? MicEffect.MicrophoneName : null;
            CableDevice = EffectName == null ? Devices.PickCable(settings.CableId) : null;
            if (speakers != null && CableDevice != null && speakers.Id == CableDevice.Id) speakers = null;
            if (speakers != null) { monitor = new Output(speakers.Id, null); monitor.Start(); }
            if (CableDevice != null) { cable = new Output(CableDevice.Id, micBuffer); cable.Start(); }
            if (EffectName != null) { cable = new MicEffect(); cable.Start(); }
            ApplyVolumes();
            UpdateMic();
        }

        // The microphone is opened only while it is really being forwarded.
        public void UpdateMic()
        {
            if (mic != null) { mic.Stop(); mic = null; }
            micBuffer.Clear();
            if (CableDevice == null || !settings.MicOn) return; // the effect leaves the voice where it is
            var device = Devices.Pick(Devices.Capture, settings.MicId);
            if (device == null) return;
            mic = new Input(device.Id, micBuffer);
            mic.Start();
        }

        public void ApplyVolumes()
        {
            if (monitor != null) monitor.Volume = (float)settings.MonitorVolume;
            if (cable != null) { cable.Volume = (float)settings.SendVolume; cable.MicVolume = (float)settings.VoiceVolume; }
        }

        public bool Play(Sound sound)
        {
            Stop(settings.Overlap ? sound.Id : null);
            if (!MonitorActive && !CableActive) return false;
            var clip = Prepare(sound);
            foreach (var o in new[] { monitor, cable })
                if (o != null && o.Running)
                    o.Add(new Voice { SoundId = sound.Id, Clip = clip, Gain = (float)sound.Volume });
            return true;
        }

        static string CacheKey(Sound s) { return s.Path + "|" + s.From.ToString("r") + "|" + s.To.ToString("r"); }

        // Decodes the sound, or takes it from memory.
        public Clip Prepare(Sound sound)
        {
            string key = CacheKey(sound);
            Clip clip;
            lock (cache)
            {
                if (cache.TryGetValue(key, out clip)) return clip;
                clip = new Clip { Path = sound.Path, From = sound.From, To = sound.To };
                cache[key] = clip;
            }
            clip.Finished += c =>
            {
                // Short sounds stay in memory for instant replay; long ones and errors do not.
                if (c.Error != null || c.Seconds > 30) lock (cache) cache.Remove(key);
                if (c.Error != null && Failed != null) Failed(sound, c.Error.Message);
            };
            clip.Start();
            return clip;
        }

        public void Forget(string path)
        {
            lock (cache) foreach (var key in cache.Keys.Where(k => k.StartsWith(path + "|", StringComparison.Ordinal)).ToList()) cache.Remove(key);
        }

        // Listening in the trim dialog: only to the headphones, never to the microphone.
        const string PreviewId = "*preview";
        public Voice Preview(Clip clip, double from, double to, double volume)
        {
            StopPreview();
            if (!MonitorActive) return null;
            var voice = new Voice { SoundId = PreviewId, Clip = clip, Gain = (float)volume, Position = Clip.Frames(from) * 2, End = Clip.Frames(to) * 2 };
            monitor.Add(voice);
            return voice;
        }
        public void StopPreview() { if (monitor != null) monitor.StopVoices(PreviewId); }
        public bool PreviewActive { get { return Progress().ContainsKey(PreviewId); } }

        public void Stop(string soundId)
        {
            if (monitor != null) monitor.StopVoices(soundId);
            if (cable != null) cable.StopVoices(soundId);
        }

        public Dictionary<string, double> Progress()
        {
            var result = new Dictionary<string, double>();
            if (cable != null) cable.Snapshot(result);
            if (monitor != null) monitor.Snapshot(result);
            return result;
        }

        public void Dispose()
        {
            if (mic != null) mic.Stop();
            if (monitor != null) monitor.Stop();
            if (cable != null) cable.Stop();
            mic = null; monitor = null; cable = null;
        }
    }
}
