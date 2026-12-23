// Declarations from the Windows SDK header audioenginebaseapo.h that MinGW does not include,
// and the layout of the file shared with the app (see src/MicEffect.cs).
#pragma once
#include <windows.h>
#include <mmreg.h>
#include <audioapotypes.h>

// Shared file: 0 magic, 8 frames written (int64), 16 heartbeat of the effect (int64), 64 stereo float ring
constexpr int RING_FRAMES = 32768; // power of two
constexpr int RING_OFFSET = 64;
constexpr int RING_BYTES = RING_OFFSET + RING_FRAMES * 8;
constexpr double RING_RATE = 48000;

constexpr HRESULT APOERR_ALREADY_INITIALIZED = (HRESULT)0x887D0001;
constexpr HRESULT APOERR_FORMAT_NOT_SUPPORTED = (HRESULT)0x887D0003;
constexpr HRESULT APOERR_ALREADY_LOCKED = (HRESULT)0x887D0006;
constexpr HRESULT APOERR_ALREADY_UNLOCKED = (HRESULT)0x887D0009;

inline constexpr GUID CLSID_Padline = { 0x6b0d5f52, 0x3c1e, 0x4f0b, { 0x9d, 0x57, 0x2a, 0x84, 0xe1, 0x7c, 0x90, 0xb6 } };
inline constexpr GUID IID_MediaType = { 0x4e997f73, 0xb71f, 0x4798, { 0x87, 0x3b, 0xed, 0x7d, 0xfc, 0xf1, 0x5b, 0x4d } };
inline constexpr GUID IID_Apo = { 0xfd7f2b29, 0x24d0, 0x4b5c, { 0xb1, 0x77, 0x59, 0x2c, 0x39, 0xf9, 0xca, 0x10 } };
inline constexpr GUID IID_ApoRT = { 0x9e1d6a6d, 0xddbc, 0x4e95, { 0xa4, 0xc7, 0xad, 0x64, 0xba, 0x37, 0x84, 0x6c } };
inline constexpr GUID IID_ApoConfiguration = { 0x0e5ed805, 0xaba6, 0x49c3, { 0x8f, 0x9a, 0x2b, 0x8c, 0x88, 0x9c, 0x4f, 0xa8 } };
inline constexpr GUID IID_SystemEffects = { 0x5fa00f27, 0xadd6, 0x499a, { 0x8a, 0x9d, 0x6b, 0x98, 0x52, 0x1f, 0xa7, 0x5b } };
inline constexpr GUID FORMAT_FLOAT = { 0x00000003, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71 } };

struct UNCOMPRESSEDAUDIOFORMAT
{
    GUID guidFormatType;
    DWORD dwSamplesPerFrame, dwBytesPerSampleContainer, dwValidBitsPerSample;
    float fFramesPerSecond;
    DWORD dwChannelMask;
};

struct IAudioMediaType : IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE IsCompressedFormat(BOOL*) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsEqual(IAudioMediaType*, DWORD*) = 0;
    virtual const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT*) = 0;
};

struct APO_CONNECTION_DESCRIPTOR
{
    int Type;
    UINT_PTR pBuffer;
    UINT32 u32MaxFrameCount;
    IAudioMediaType* pFormat;
    UINT32 u32Signature;
};

struct APO_REG_PROPERTIES
{
    CLSID clsid;
    int Flags;
    WCHAR szFriendlyName[256], szCopyrightInfo[256];
    UINT32 u32MajorVersion, u32MinorVersion;
    UINT32 u32MinInputConnections, u32MaxInputConnections, u32MinOutputConnections, u32MaxOutputConnections;
    UINT32 u32MaxInstances, u32NumAPOInterfaces;
    IID iidAPOInterfaceList[1];
};

struct IAudioProcessingObject : IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE Reset() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetLatency(HNSTIME*) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetRegistrationProperties(APO_REG_PROPERTIES**) = 0;
    virtual HRESULT STDMETHODCALLTYPE Initialize(UINT32, BYTE*) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsInputFormatSupported(IAudioMediaType*, IAudioMediaType*, IAudioMediaType**) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsOutputFormatSupported(IAudioMediaType*, IAudioMediaType*, IAudioMediaType**) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetInputChannelCount(UINT32*) = 0;
};
struct IAudioProcessingObjectRT : IUnknown
{
    virtual void STDMETHODCALLTYPE APOProcess(UINT32, APO_CONNECTION_PROPERTY**, UINT32, APO_CONNECTION_PROPERTY**) = 0;
    virtual UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32) = 0;
    virtual UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32) = 0;
};
struct IAudioProcessingObjectConfiguration : IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE LockForProcess(UINT32, APO_CONNECTION_DESCRIPTOR**, UINT32, APO_CONNECTION_DESCRIPTOR**) = 0;
    virtual HRESULT STDMETHODCALLTYPE UnlockForProcess() = 0;
};
struct IAudioSystemEffects : IUnknown {};
