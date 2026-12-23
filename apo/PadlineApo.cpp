// Padline microphone effect: a Windows audio processing object (APO) that adds
// the sounds played in Padline to the microphone signal.
//
// It runs inside the Windows audio engine. The voice only passes through: nothing
// from the microphone is stored or sent anywhere. Sounds arrive in a small shared
// file written by the app. Its content is not trusted: indices and samples are checked.

#include <windows.h>
#include <mmreg.h>
#include <new>
#include <atomic>
#include <cmath>
#include <cstring>
#include "Apo.h"

#ifndef MIX_PATH
#define MIX_PATH L"C:\\ProgramData\\Padline\\mix.bin"
#endif

static std::atomic<long> liveObjects(0);

// ---------- reader of the shared ring ----------

class MixReader
{
    HANDLE file = INVALID_HANDLE_VALUE, mapping = nullptr;
    unsigned char* view = nullptr;
    double position = 0;     // next frame to read, in ring frames
    double step = 1;
    double target = 0, limit = 0;
    bool primed = false;

    std::atomic<LONGLONG>* Written() const { return reinterpret_cast<std::atomic<LONGLONG>*>(view + 8); }
    std::atomic<LONGLONG>* Heartbeat() const { return reinterpret_cast<std::atomic<LONGLONG>*>(view + 16); }

    float At(LONGLONG frame, int channel) const
    {
        const float* ring = reinterpret_cast<const float*>(view + RING_OFFSET);
        float x = ring[((unsigned long long)frame & (RING_FRAMES - 1)) * 2 + channel];
        if (x >= -1.0f && x <= 1.0f) return x;
        return x > 1.0f ? 1.0f : x < -1.0f ? -1.0f : 0.0f; // the last case is NaN
    }

public:
    ~MixReader() { Close(); }

    void Open(float rate)
    {
        Close();
        step = RING_RATE / rate;
        file = CreateFileW(MIX_PATH, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
        if (file == INVALID_HANDLE_VALUE) return;
        LARGE_INTEGER size;
        if (!GetFileSizeEx(file, &size) || size.QuadPart < RING_BYTES) { Close(); return; }
        mapping = CreateFileMappingW(file, nullptr, PAGE_READWRITE, 0, RING_BYTES, nullptr);
        if (mapping) view = static_cast<unsigned char*>(MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, RING_BYTES));
        if (!view) { Close(); return; }
        // Bring every page into memory now, not in the real-time thread.
        volatile unsigned char sink = 0;
        for (int i = 0; i < RING_BYTES; i += 4096) sink = view[i];
        (void)sink;
        primed = false;
    }

    void Close()
    {
        if (view) UnmapViewOfFile(view);
        if (mapping) CloseHandle(mapping);
        if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
        view = nullptr; mapping = nullptr; file = INVALID_HANDLE_VALUE;
    }

    // Adds sound to interleaved samples. Returns true if anything audible was added.
    bool Mix(float* samples, UINT32 frames, UINT32 channels)
    {
        if (!view) return false;
        Heartbeat()->fetch_add(1, std::memory_order_relaxed);
        LONGLONG written = Written()->load(std::memory_order_acquire);
        double need = frames * step + 2;
        target = need + RING_RATE * 0.030;
        limit = need + RING_RATE * 0.150;
        double ahead = (double)written - position;
        if (!primed || ahead > limit || ahead < 0 || ahead > RING_FRAMES)
        {
            // Start, or catch up after a pause or clock drift.
            if (primed && ahead < 0) primed = false;
            if (!primed)
            {
                if (written == lastSeen) return false; // the app is not running
                lastSeen = written;
            }
            if (written < (LONGLONG)target) return false;
            position = std::floor((double)written - target);
            primed = true;
            ahead = (double)written - position;
        }
        if (ahead < need) { primed = false; lastSeen = written; return false; }

        bool audible = false;
        for (UINT32 i = 0; i < frames; i++)
        {
            LONGLONG whole = (LONGLONG)position;
            float part = (float)(position - (double)whole);
            float left = At(whole, 0) + (At(whole + 1, 0) - At(whole, 0)) * part;
            float right = At(whole, 1) + (At(whole + 1, 1) - At(whole, 1)) * part;
            position += step;
            if (left == 0 && right == 0) continue;
            audible = true;
            for (UINT32 c = 0; c < channels; c++)
            {
                float add = channels == 2 ? (c == 0 ? left : right) : (left + right) * 0.5f;
                float& s = samples[i * channels + c];
                s = Limit(s + add);
            }
        }
        return audible;
    }

private:
    LONGLONG lastSeen = -1;

    static float Limit(float x)
    {
        float a = std::fabs(x);
        if (a <= 0.8f) return x;
        float over = (a - 0.8f) / 0.2f;
        return std::copysign(0.8f + 0.2f * over / (1 + over), x);
    }
};

// ---------- the APO ----------

class PadlineApo final : public IAudioProcessingObject, public IAudioProcessingObjectRT,
                         public IAudioProcessingObjectConfiguration, public IAudioSystemEffects
{
    // The audio engine may wrap this object in another one (COM aggregation).
    struct Inner final : IUnknown
    {
        PadlineApo* self;
        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override { return self->InnerQuery(iid, out); }
        ULONG STDMETHODCALLTYPE AddRef() override { return ++self->references; }
        ULONG STDMETHODCALLTYPE Release() override
        {
            ULONG left = --self->references;
            if (left == 0) delete self;
            return left;
        }
    };

    std::atomic<ULONG> references;
    IUnknown* outer;
    UINT32 channels = 0;
    bool locked = false;
    MixReader mix;

    HRESULT InnerQuery(REFIID iid, void** out)
    {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid == IID_IUnknown) *out = static_cast<IUnknown*>(&inner);
        else if (iid == IID_Apo) *out = static_cast<IAudioProcessingObject*>(this);
        else if (iid == IID_ApoRT) *out = static_cast<IAudioProcessingObjectRT*>(this);
        else if (iid == IID_ApoConfiguration) *out = static_cast<IAudioProcessingObjectConfiguration*>(this);
        else if (iid == IID_SystemEffects) *out = static_cast<IAudioSystemEffects*>(this);
        else return E_NOINTERFACE;
        static_cast<IUnknown*>(*out)->AddRef();
        return S_OK;
    }

    // 32-bit float only; input and output must be alike.
    static HRESULT CheckFormat(IAudioMediaType* opposite, IAudioMediaType* wanted, IAudioMediaType** supported)
    {
        if (!wanted || !supported) return E_POINTER;
        *supported = nullptr;
        UNCOMPRESSEDAUDIOFORMAT f, o;
        HRESULT hr = wanted->GetUncompressedAudioFormat(&f);
        if (FAILED(hr)) return hr;
        if (!(f.guidFormatType == FORMAT_FLOAT) || f.dwBytesPerSampleContainer != 4
            || f.dwSamplesPerFrame == 0 || f.dwSamplesPerFrame > 32 || !(f.fFramesPerSecond >= 8000 && f.fFramesPerSecond <= 384000))
            return APOERR_FORMAT_NOT_SUPPORTED;
        if (opposite)
        {
            hr = opposite->GetUncompressedAudioFormat(&o);
            if (FAILED(hr)) return hr;
            if (o.dwSamplesPerFrame != f.dwSamplesPerFrame || o.fFramesPerSecond != f.fFramesPerSecond) return APOERR_FORMAT_NOT_SUPPORTED;
        }
        wanted->AddRef();
        *supported = wanted;
        return S_OK;
    }

public:
    Inner inner;

    explicit PadlineApo(IUnknown* wrapper) : references(1)
    {
        inner.self = this;
        outer = wrapper ? wrapper : &inner;
        ++liveObjects;
    }
    ~PadlineApo() { --liveObjects; }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override { return outer->QueryInterface(iid, out); }
    ULONG STDMETHODCALLTYPE AddRef() override { return outer->AddRef(); }
    ULONG STDMETHODCALLTYPE Release() override { return outer->Release(); }

    // IAudioProcessingObject
    HRESULT STDMETHODCALLTYPE Reset() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE GetLatency(HNSTIME* time) override
    {
        if (!time) return E_POINTER;
        *time = 0;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetRegistrationProperties(APO_REG_PROPERTIES** out) override
    {
        if (!out) return E_POINTER;
        auto p = static_cast<APO_REG_PROPERTIES*>(CoTaskMemAlloc(sizeof(APO_REG_PROPERTIES)));
        *out = p;
        if (!p) return E_OUTOFMEMORY;
        memset(p, 0, sizeof *p);
        p->clsid = CLSID_Padline;
        p->Flags = 0xF; // in place; same channels, rate and sample size
        wcscpy(p->szFriendlyName, L"Padline");
        wcscpy(p->szCopyrightInfo, L"MIT License");
        p->u32MajorVersion = 1;
        p->u32MinInputConnections = p->u32MaxInputConnections = 1;
        p->u32MinOutputConnections = p->u32MaxOutputConnections = 1;
        p->u32MaxInstances = 0xFFFFFFFF;
        p->u32NumAPOInterfaces = 1;
        p->iidAPOInterfaceList[0] = IID_Apo;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Initialize(UINT32, BYTE*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE IsInputFormatSupported(IAudioMediaType* o, IAudioMediaType* w, IAudioMediaType** s) override { return CheckFormat(o, w, s); }
    HRESULT STDMETHODCALLTYPE IsOutputFormatSupported(IAudioMediaType* o, IAudioMediaType* w, IAudioMediaType** s) override { return CheckFormat(o, w, s); }
    HRESULT STDMETHODCALLTYPE GetInputChannelCount(UINT32* count) override
    {
        if (!count) return E_POINTER;
        *count = channels;
        return S_OK;
    }

    // IAudioProcessingObjectConfiguration
    HRESULT STDMETHODCALLTYPE LockForProcess(UINT32 ins, APO_CONNECTION_DESCRIPTOR** in, UINT32 outs, APO_CONNECTION_DESCRIPTOR** out) override
    {
        if (locked) return APOERR_ALREADY_LOCKED;
        if (ins != 1 || outs != 1 || !in || !out || !in[0] || !out[0] || !in[0]->pFormat || !out[0]->pFormat) return E_INVALIDARG;
        IAudioMediaType* same = nullptr;
        HRESULT hr = CheckFormat(out[0]->pFormat, in[0]->pFormat, &same);
        if (FAILED(hr)) return hr;
        UNCOMPRESSEDAUDIOFORMAT f;
        hr = same->GetUncompressedAudioFormat(&f);
        same->Release();
        if (FAILED(hr)) return hr;
        channels = f.dwSamplesPerFrame;
        mix.Open(f.fFramesPerSecond); // without the file the voice simply passes through
        locked = true;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE UnlockForProcess() override
    {
        if (!locked) return APOERR_ALREADY_UNLOCKED;
        locked = false;
        mix.Close();
        return S_OK;
    }

    // IAudioProcessingObjectRT: no locks, allocation or system calls here
    void STDMETHODCALLTYPE APOProcess(UINT32, APO_CONNECTION_PROPERTY** in, UINT32, APO_CONNECTION_PROPERTY** out) override
    {
        APO_CONNECTION_PROPERTY* from = in[0];
        APO_CONNECTION_PROPERTY* to = out[0];
        UINT32 frames = from->u32ValidFrameCount;
        size_t bytes = (size_t)frames * channels * sizeof(float);
        float* samples = reinterpret_cast<float*>(to->pBuffer);
        to->u32ValidFrameCount = frames;
        if (from->u32BufferFlags == BUFFER_INVALID) { to->u32BufferFlags = BUFFER_INVALID; return; }
        bool silent = from->u32BufferFlags == BUFFER_SILENT;
        if (silent) memset(samples, 0, bytes);
        else if (from->pBuffer != to->pBuffer) memmove(samples, reinterpret_cast<void*>(from->pBuffer), bytes);
        bool added = mix.Mix(samples, frames, channels);
        to->u32BufferFlags = silent && !added ? BUFFER_SILENT : BUFFER_VALID;
    }
    UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32 frames) override { return frames; }
    UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32 frames) override { return frames; }
};

// ---------- DLL entry points ----------

struct Factory final : IClassFactory
{
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override
    {
        if (!out) return E_POINTER;
        if (iid == IID_IUnknown || iid == IID_IClassFactory) { *out = this; return S_OK; }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return 2; } // static object
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* wrapper, REFIID iid, void** out) override
    {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (wrapper && !(iid == IID_IUnknown)) return CLASS_E_NOAGGREGATION;
        auto apo = new (std::nothrow) PadlineApo(wrapper);
        if (!apo) return E_OUTOFMEMORY;
        HRESULT hr = apo->inner.QueryInterface(iid, out);
        apo->inner.Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override { lock ? ++liveObjects : --liveObjects; return S_OK; }
};

static Factory factory;

extern "C" HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID clsid, REFIID iid, void** out)
{
    if (!out) return E_POINTER;
    *out = nullptr;
    return clsid == CLSID_Padline ? factory.QueryInterface(iid, out) : CLASS_E_CLASSNOTAVAILABLE;
}

extern "C" HRESULT STDAPICALLTYPE DllCanUnloadNow() { return liveObjects == 0 ? S_OK : S_FALSE; }

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, void*)
{
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(module);
    return TRUE;
}
