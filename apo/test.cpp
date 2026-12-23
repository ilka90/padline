// Loads the effect like the audio engine does, outside of Windows audio.
//   test.exe effect.dll mix.bin          checks with a made-up ring
//   test.exe effect.dll mix.bin live     listens in real time to what the app writes
#include <cstdio>
#include <cmath>
#include <vector>
#include <string>
#include "Apo.h"

static int failures = 0;
static void Check(const char* name, bool ok) { if (!ok) failures++; printf("%s %s\n", ok ? "PASS" : "FAIL", name); }

struct Format : IAudioMediaType
{
    UNCOMPRESSEDAUDIOFORMAT f;
    Format(DWORD channels, float rate, DWORD bytes = 4) { f = { FORMAT_FLOAT, channels, bytes, bytes * 8, rate, 0 }; }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID, void**) override { return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return 2; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE IsCompressedFormat(BOOL* b) override { *b = FALSE; return S_OK; }
    HRESULT STDMETHODCALLTYPE IsEqual(IAudioMediaType*, DWORD*) override { return S_OK; }
    const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() override { return nullptr; }
    HRESULT STDMETHODCALLTYPE GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT* o) override { *o = f; return S_OK; }
};

struct Wrapper : IUnknown // stands for the audio engine's aggregating object
{
    IUnknown* inner = nullptr; ULONG refs = 1;
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID i, void** o) override { if (i == IID_IUnknown) { *o = this; AddRef(); return S_OK; } return inner->QueryInterface(i, o); }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    ULONG STDMETHODCALLTYPE Release() override { return --refs; }
};

static IClassFactory* factory;
static unsigned char* ring;
static LONGLONG written = 0;

static void Push(int frames, float value)
{
    float* r = (float*)(ring + RING_OFFSET);
    for (int i = 0; i < frames; i++, written++) r[(written % RING_FRAMES) * 2] = r[(written % RING_FRAMES) * 2 + 1] = value;
    *(volatile LONGLONG*)(ring + 8) = written;
}

struct Session
{
    IAudioProcessingObjectRT* rt = nullptr; IAudioProcessingObjectConfiguration* cfg = nullptr;
    Format format; UINT32 channels; std::vector<float> buffer; APO_BUFFER_FLAGS flags = BUFFER_VALID; HRESULT hr;
    Session(UINT32 ch, float rate) : format(ch, rate), channels(ch)
    {
        factory->CreateInstance(nullptr, IID_ApoRT, (void**)&rt);
        rt->QueryInterface(IID_ApoConfiguration, (void**)&cfg);
        APO_CONNECTION_DESCRIPTOR d = { 0, 0, 480, &format, 0 }, *p = &d;
        hr = cfg->LockForProcess(1, &p, 1, &p);
    }
    float Run(UINT32 frames, float voice, bool silent = false)
    {
        buffer.assign(frames * channels, silent ? 99.0f : voice);
        APO_CONNECTION_PROPERTY c = { (UINT_PTR)buffer.data(), frames, silent ? BUFFER_SILENT : BUFFER_VALID, 0 }, *p = &c;
        rt->APOProcess(1, &p, 1, &p);
        flags = c.u32BufferFlags;
        return buffer[0];
    }
    bool All(float v) { for (float x : buffer) if (!(std::fabs(x - v) < 1e-4f)) return false; return true; }
    ~Session() { cfg->UnlockForProcess(); cfg->Release(); rt->Release(); }
};

int main(int argc, char** argv)
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    HANDLE file = CreateFileA(argv[2], GENERIC_READ | GENERIC_WRITE, 3, nullptr, OPEN_ALWAYS, 0, nullptr);
    HANDLE map = CreateFileMappingA(file, nullptr, PAGE_READWRITE, 0, RING_BYTES, nullptr);
    ring = (unsigned char*)MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, RING_BYTES);
    HMODULE dll = LoadLibraryA(argv[1]);
    if (!ring || !dll) { printf("FAIL cannot open: %lu\n", GetLastError()); return 1; }
    auto get = (HRESULT(STDAPICALLTYPE*)(REFCLSID, REFIID, void**))GetProcAddress(dll, "DllGetClassObject");
    auto unload = (HRESULT(STDAPICALLTYPE*)())GetProcAddress(dll, "DllCanUnloadNow");
    get(CLSID_Padline, IID_IClassFactory, (void**)&factory);

    if (argc > 3)
    {
        Session s(2, 48000);
        LARGE_INTEGER f, a, b; QueryPerformanceFrequency(&f); QueryPerformanceCounter(&a);
        timeBeginPeriod(1);
        float peak = 0; int blocks = 0, audible = 0, gaps = 0; bool started = false, was = false;
        while (blocks < 400) // 4 seconds in 10 ms blocks
        {
            QueryPerformanceCounter(&b);
            if ((b.QuadPart - a.QuadPart) * 100 / f.QuadPart <= blocks) { Sleep(1); continue; }
            s.Run(480, 0, true); blocks++;
            bool on = s.flags == BUFFER_VALID;
            for (float x : s.buffer) peak = std::fmax(peak, std::fabs(x));
            if (on) { audible++; if (started && !was) gaps++; started = true; }
            was = on;
        }
        printf("live: %d ms audible, peak %.2f, interruptions %d\n", audible * 10, peak, gaps);
        return 0;
    }

    memset(ring, 0, RING_BYTES);
    {
        Session s(2, 48000);
        Check("format accepted", s.hr == S_OK);
        s.Run(480, 0.1f);
        Check("voice untouched when the app is closed", s.All(0.1f));
        s.Run(480, 0, true);
        Check("silence stays silence", s.flags == BUFFER_SILENT && s.All(0));
        for (int i = 0; i < 20; i++) { Push(480, 0.25f); s.Run(480, 0.1f); }
        Check("sound is added to the voice", s.All(0.35f));
        s.Run(480, 0, true); Push(480, 0.25f);
        Check("sound is heard while the microphone is silent", s.flags == BUFFER_VALID && s.All(0.25f));
        for (int i = 0; i < 20; i++) { Push(480, 1.0f); s.Run(480, 0.9f); }
        Check("loud mix stays under full scale", s.buffer[0] > 0.9f && s.buffer[0] <= 1.0f);
        for (int i = 0; i < 20; i++) s.Run(480, 0.1f);
        Check("voice returns when the app stops", s.All(0.1f));
        for (int i = 0; i < 20; i++) { Push(480, NAN); s.Run(480, 0.1f); }
        Check("damaged samples are ignored", s.All(0.1f));
        Push(9600, INFINITY); s.Run(480, 0.1f);
        *(volatile LONGLONG*)(ring + 8) = -5; s.Run(480, 0.1f);
        *(volatile LONGLONG*)(ring + 8) = 0x7fffffffffffffffLL; for (int i = 0; i < 5; i++) s.Run(480, 0.1f);
        Check("damaged counters do not crash", std::isfinite(s.buffer[0]));
        Check("heartbeat is visible to the app", *(LONGLONG*)(ring + 16) > 0);
    }
    memset(ring, 0, RING_BYTES); written = 0;
    for (float rate : { 16000.0f, 44100.0f, 96000.0f })
        for (UINT32 ch : { 1u, 4u })
        {
            Session s(ch, rate);
            UINT32 frames = (UINT32)(rate / 100);
            for (int i = 0; i < 300; i++) { Push(480, 0.25f); s.Run(frames, 0.1f); }
            char name[80]; sprintf(name, "%.0f Hz, %u channels", rate, ch);
            Check(name, s.hr == S_OK && s.All(0.35f));
        }
    {
        // The app's clock running 0.5% fast must be absorbed without losing the sound.
        Session s(2, 48000); int silent = 0;
        for (int i = 0; i < 6000; i++) { Push(i % 2 ? 484 : 481, 0.25f); s.Run(480, 0.1f); if (i > 10 && !s.All(0.35f)) silent++; }
        Check("one minute of clock drift", silent == 0);
    }
    {
        Format pcm(2, 48000, 2), ok(2, 48000), mono(1, 48000); IAudioMediaType* r = nullptr; IAudioProcessingObject* a = nullptr;
        factory->CreateInstance(nullptr, IID_Apo, (void**)&a);
        Check("unsuitable formats are refused", FAILED(a->IsInputFormatSupported(nullptr, &pcm, &r)) && FAILED(a->IsInputFormatSupported(&mono, &ok, &r)));
        a->Release();
        Wrapper w; IAudioProcessingObject* x = nullptr;
        HRESULT hr = factory->CreateInstance(&w, IID_IUnknown, (void**)&w.inner);
        w.inner->QueryInterface(IID_Apo, (void**)&x);
        Check("aggregation", hr == S_OK && w.refs == 2);
        x->Release(); w.inner->Release();
        Check("nothing leaked", unload() == S_OK && w.refs == 1);
    }
    printf(failures ? "%d FAILED\n" : "ALL PASSED\n", failures);
    return failures;
}
