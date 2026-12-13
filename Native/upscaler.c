/*
 * TwistyUpscaler: the temporal upscaler helper for TwistyFPS (Gorilla Tag, Windows x64, D3D11 + OpenVR).
 *
 * In VR, URP renders straight into the headset's eye textures, and render scale shrinks those textures; SteamVR's
 * compositor then stretches them to the display. This helper sits at that hand-over: it hooks
 * IVRCompositor_026::Submit (vtable slot 5, the interface the game's OpenVR plugin uses), rebuilds each small eye
 * image at full resolution from this frame's jittered samples, URP's motion vectors and its own history, and submits
 * that instead. Anything it does not understand is passed through untouched.
 *
 * The submitted picture mirrors the game's own: the same texture format family (8-bit RGBA stays 8-bit RGBA, holding
 * sRGB-encoded values when the game's view is sRGB) and the game's own EColorSpace. Some OpenVR runtimes only handle
 * what games commonly send: xrizer (OpenVR on OpenXR, Linux) panics on ColorSpace_Linear. The temporal history is
 * kept separately in RGBA16F so small changes keep accumulating.
 *
 * Video memory: the picture is never larger than the game's own resolution (TwistyFPS sends the ratio), so the
 * runtime never needs a bigger swapchain than the unmodded game. Before allocating, the helper checks the DXGI memory
 * budget for its own textures, a possible runtime swapchain and a margin, and passes frames through if there isn't
 * room: a runtime that can't allocate may crash the game (xrizer panics when WiVRn runs out of device memory).
 *
 * TwistyFPS.dll feeds it once per frame through a Unity plugin event (render thread, same thread as Submit): the
 * motion-vector texture, the sub-pixel jitter it applied to the camera, the render scale and the sharpness.
 *
 * No C runtime: built with clang for x86_64-pc-windows-msvc, linked against kernel32 only. D3D11 is used through
 * its COM vtables (slot numbers checked against mingw-w64's d3d11.h); shaders are compiled at load time with
 * d3dcompiler_47.dll, which ships with Windows and with Proton.
 */

typedef unsigned int UINT;
typedef int HRESULT;
typedef int BOOL;
typedef unsigned long DWORD;
typedef unsigned long long SIZE_T;
typedef void* HMODULE;
typedef long long (*FARPROC)(void);

#define API __declspec(dllexport)

/* Video memory kept free on top of what the helper and a runtime swapchain need. The test builds a variant with an
 * impossible margin to check that a refusal passes frames through. */
#ifndef TU_MEMORY_MARGIN_MB
#define TU_MEMORY_MARGIN_MB 384
#endif
#define VT(o) (*(void***)(o))

__declspec(dllimport) HMODULE __stdcall GetModuleHandleA(const char* name);
__declspec(dllimport) HMODULE __stdcall LoadLibraryA(const char* name);
__declspec(dllimport) FARPROC __stdcall GetProcAddress(HMODULE module, const char* name);
__declspec(dllimport) BOOL __stdcall VirtualProtect(void* address, SIZE_T size, DWORD protect, DWORD* oldProtect);

/* Freestanding support the compiler may call into. Volatile keeps these loops from being turned back into calls. */
int _fltused = 0;

void* memset(void* dst, int value, SIZE_T n)
{
    volatile unsigned char* p = (volatile unsigned char*)dst;
    while (n--)
        *p++ = (unsigned char)value;
    return dst;
}

void* memcpy(void* dst, const void* src, SIZE_T n)
{
    volatile unsigned char* d = (volatile unsigned char*)dst;
    const unsigned char* s = (const unsigned char*)src;
    while (n--)
        *d++ = *s++;
    return dst;
}

/* ---- D3D11 / DXGI subset ------------------------------------------------------------------------------------ */

enum
{
    FMT_R32G32B32A32_TYPELESS = 1, FMT_R32G32B32A32_FLOAT = 2,
    FMT_R16G16B16A16_TYPELESS = 9, FMT_R16G16B16A16_FLOAT = 10,
    FMT_R32G32_TYPELESS = 15, FMT_R32G32_FLOAT = 16,
    FMT_R10G10B10A2_TYPELESS = 23, FMT_R10G10B10A2_UNORM = 24,
    FMT_R11G11B10_FLOAT = 26,
    FMT_R8G8B8A8_TYPELESS = 27, FMT_R8G8B8A8_UNORM = 28, FMT_R8G8B8A8_UNORM_SRGB = 29,
    FMT_R16G16_TYPELESS = 33, FMT_R16G16_FLOAT = 34,
    FMT_B8G8R8A8_UNORM = 87, FMT_B8G8R8X8_UNORM = 88,
    FMT_B8G8R8A8_TYPELESS = 90, FMT_B8G8R8A8_UNORM_SRGB = 91,
    FMT_B8G8R8X8_TYPELESS = 92, FMT_B8G8R8X8_UNORM_SRGB = 93,
};

enum { SRV_TEXTURE2D = 4, SRV_TEXTURE2DARRAY = 5, UAV_TEXTURE2D = 4 };
enum { BIND_CONSTANT_BUFFER = 0x4, BIND_SHADER_RESOURCE = 0x8, BIND_RENDER_TARGET = 0x20, BIND_UNORDERED_ACCESS = 0x80 };
enum { USAGE_DEFAULT = 0, USAGE_DYNAMIC = 2, CPU_ACCESS_WRITE = 0x10000, MAP_WRITE_DISCARD = 4 };

typedef struct
{
    UINT Width, Height, MipLevels, ArraySize;
    int Format;
    UINT SampleCount, SampleQuality;
    int Usage;
    UINT BindFlags, CPUAccessFlags, MiscFlags;
} TexDesc;

typedef struct { int Format; int ViewDimension; UINT u[4]; } SrvDesc;  /* union sized for TEX2D_ARRAY_SRV */
typedef struct { int Format; int ViewDimension; UINT u[3]; } UavDesc;  /* union sized for TEX2D_ARRAY_UAV */

typedef struct
{
    int Filter, AddressU, AddressV, AddressW;
    float MipLODBias;
    UINT MaxAnisotropy;
    int ComparisonFunc;
    float BorderColor[4];
    float MinLOD, MaxLOD;
} SamplerDesc;

typedef struct { UINT ByteWidth; int Usage; UINT BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride; } BufferDesc;
typedef struct { void* pData; UINT RowPitch, DepthPitch; } Mapped;

/* IUnknown */
static void Release(void* o)
{
    if (o)
        ((unsigned long (*)(void*))VT(o)[2])(o);
}
#define RELEASE(p) do { Release(p); (p) = 0; } while (0)

/* ID3D11DeviceChild / ID3D11Texture2D */
static void* TexDevice(void* tex) { void* d = 0; ((void (*)(void*, void**))VT(tex)[3])(tex, &d); return d; }
static void TexGetDesc(void* tex, TexDesc* d) { ((void (*)(void*, TexDesc*))VT(tex)[10])(tex, d); }

/* ID3D11Device */
static HRESULT DevCreateBuffer(void* dev, const BufferDesc* d, void** out) { return ((HRESULT (*)(void*, const BufferDesc*, const void*, void**))VT(dev)[3])(dev, d, 0, out); }
static HRESULT DevCreateTexture2D(void* dev, const TexDesc* d, void** out) { return ((HRESULT (*)(void*, const TexDesc*, const void*, void**))VT(dev)[5])(dev, d, 0, out); }
static HRESULT DevCreateSrv(void* dev, void* res, const SrvDesc* d, void** out) { return ((HRESULT (*)(void*, void*, const SrvDesc*, void**))VT(dev)[7])(dev, res, d, out); }
static HRESULT DevCreateUav(void* dev, void* res, const UavDesc* d, void** out) { return ((HRESULT (*)(void*, void*, const UavDesc*, void**))VT(dev)[8])(dev, res, d, out); }
static HRESULT DevCreateCs(void* dev, const void* code, SIZE_T len, void** out) { return ((HRESULT (*)(void*, const void*, SIZE_T, void*, void**))VT(dev)[18])(dev, code, len, 0, out); }
static HRESULT DevCreateSampler(void* dev, const SamplerDesc* d, void** out) { return ((HRESULT (*)(void*, const SamplerDesc*, void**))VT(dev)[23])(dev, d, out); }
static void DevGetContext(void* dev, void** out) { ((void (*)(void*, void**))VT(dev)[40])(dev, out); }

/* ID3D11DeviceContext */
static HRESULT CtxMap(void* c, void* res, Mapped* m) { return ((HRESULT (*)(void*, void*, UINT, int, UINT, Mapped*))VT(c)[14])(c, res, 0, MAP_WRITE_DISCARD, 0, m); }
static void CtxUnmap(void* c, void* res) { ((void (*)(void*, void*, UINT))VT(c)[15])(c, res, 0); }
static void CtxDispatch(void* c, UINT x, UINT y, UINT z) { ((void (*)(void*, UINT, UINT, UINT))VT(c)[41])(c, x, y, z); }
static void CtxCSSetSrvs(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**))VT(c)[67])(c, 0, n, v); }
static void CtxCSSetUavs(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**, const UINT*))VT(c)[68])(c, 0, n, v, 0); }
static void CtxCSSetShader(void* c, void* cs) { ((void (*)(void*, void*, void**, UINT))VT(c)[69])(c, cs, 0, 0); }
static void CtxCSSetSamplers(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**))VT(c)[70])(c, 0, n, v); }
static void CtxCSSetCbs(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**))VT(c)[71])(c, 0, n, v); }
static void CtxCSGetSrvs(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**))VT(c)[105])(c, 0, n, v); }
static void CtxCSGetUavs(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**))VT(c)[106])(c, 0, n, v); }
static void CtxCSGetShader(void* c, void** cs) { UINT n = 0; ((void (*)(void*, void**, void**, UINT*))VT(c)[107])(c, cs, 0, &n); }
static void CtxCSGetSamplers(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**))VT(c)[108])(c, 0, n, v); }
static void CtxCSGetCbs(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**))VT(c)[109])(c, 0, n, v); }

/* ID3DBlob */
static const void* BlobData(void* b) { return ((const void* (*)(void*))VT(b)[3])(b); }
static SIZE_T BlobSize(void* b) { return ((SIZE_T (*)(void*))VT(b)[4])(b); }

/* DXGI: the adapter's memory budget (IDXGIDevice::GetAdapter = 7, IDXGIAdapter3::QueryVideoMemoryInfo = 14). */
typedef struct { unsigned long Data1; unsigned short Data2, Data3; unsigned char Data4[8]; } Guid;
static const Guid IID_DXGIDevice = { 0x54ec77fa, 0x1377, 0x44e6, { 0x8c, 0x32, 0x88, 0xfd, 0x5f, 0x44, 0xc8, 0x4c } };
static const Guid IID_DXGIAdapter3 = { 0x645967a4, 0x1392, 0x4310, { 0xa7, 0x98, 0x80, 0x53, 0xce, 0x3e, 0x93, 0xfd } };
typedef struct { unsigned long long Budget, CurrentUsage, AvailableForReservation, CurrentReservation; } VideoMemoryInfo;
static HRESULT QueryInterface(void* o, const Guid* iid, void** out) { return ((HRESULT (*)(void*, const Guid*, void**))VT(o)[0])(o, iid, out); }
static HRESULT DxgiGetAdapter(void* device, void** out) { return ((HRESULT (*)(void*, void**))VT(device)[7])(device, out); }
static HRESULT DxgiQueryMemory(void* adapter3, VideoMemoryInfo* info) { return ((HRESULT (*)(void*, UINT, int, VideoMemoryInfo*))VT(adapter3)[14])(adapter3, 0, 0 /* LOCAL */, info); }

typedef HRESULT (*PFN_D3DCompile)(const void* src, SIZE_T len, const char* name, const void* defines, void* include,
                                  const char* entry, const char* target, UINT flags1, UINT flags2, void** code, void** errors);

/* ---- OpenVR subset (openvr.h v1.14.15, IVRCompositor_026) ---------------------------------------------------- */

typedef struct { void* handle; int eType; int eColorSpace; } VRTexture;
typedef struct { VRTexture t; float pose[12]; } VRTextureWithPose;
typedef struct { float uMin, vMin, uMax, vMax; } VRBounds;
typedef int (*PFN_Submit)(void* self, int eye, const VRTexture* tex, const VRBounds* bounds, int flags);
typedef void* (*PFN_GetGenericInterface)(const char* version, int* error);

enum { TEXTURE_DIRECTX = 0, COLORSPACE_AUTO = 0, COLORSPACE_GAMMA = 1, COLORSPACE_LINEAR = 2 };
enum { SUBMIT_LENS_DISTORTION_APPLIED = 0x01, SUBMIT_TEXTURE_WITH_POSE = 0x08 };
enum { SUBMIT_SLOT = 5 };

/* ---- The shader ------------------------------------------------------------------------------------------------ */

/* One dispatch per eye. Each output pixel gathers the 3x3 input samples around it (weighted by their distance to
 * the pixel centre, after the frame's jitter), takes the longest motion vector in that 3x3 (so edges of moving
 * things follow the thing), reprojects the history with a 5-tap Catmull-Rom, clamps it to the neighbourhood's
 * colour range (variance clipping in YCoCg) and blends. Closer samples and faster motion lean on the new frame. */
static const char k_shader[] =
"cbuffer Params : register(b0)\n"
"{\n"
"    float4 InRect;      // xy: input rect origin (px), zw: input rect size (px)\n"
"    float4 OutSize;     // xy: output size (px), zw: 1 / size\n"
"    float2 Jitter;      // this frame's sample offset in texture space (input px)\n"
"    float Sharpness;\n"
"    float Reset;\n"
"    float MotionValid;\n"
"    float EncodeSrgb;   // 1: the display texture stores sRGB-encoded values (the game's view was sRGB)\n"
"    float2 Pad;\n"
"};\n"
"Texture2DArray<float4> InColor : register(t0);\n"
"Texture2DArray<float2> InMotion : register(t1);\n"
"Texture2D<float4> History : register(t2);\n"
"RWTexture2D<float4> Output : register(u0);   // history, linear RGBA16F\n"
"RWTexture2D<float4> Display : register(u1);  // what is submitted, in the game's own format and encoding\n"
"SamplerState LinearClamp : register(s0);\n"
"\n"
"float3 ToYCoCg(float3 c) { return float3(dot(c, float3(0.25, 0.5, 0.25)), dot(c, float3(0.5, 0.0, -0.5)), dot(c, float3(-0.25, 0.5, -0.25))); }\n"
"float3 FromYCoCg(float3 c) { return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z); }\n"
"float3 ToSrgb(float3 c)\n"
"{\n"
"    c = saturate(c);\n"
"    return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1.0 / 2.4) - 0.055;\n"
"}\n"
"\n"
"float3 HistoryCatmullRom(float2 uv)\n"
"{\n"
"    float2 pos = uv * OutSize.xy;\n"
"    float2 c = floor(pos - 0.5) + 0.5;\n"
"    float2 f = pos - c;\n"
"    float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));\n"
"    float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);\n"
"    float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));\n"
"    float2 w3 = f * f * (-0.5 + 0.5 * f);\n"
"    float2 w12 = w1 + w2;\n"
"    float2 t0 = (c - 1.0) * OutSize.zw;\n"
"    float2 t12 = (c + w2 / w12) * OutSize.zw;\n"
"    float2 t3 = (c + 2.0) * OutSize.zw;\n"
"    float wa = w12.x * w0.y;\n"
"    float wb = w0.x * w12.y;\n"
"    float wc = w12.x * w12.y;\n"
"    float wd = w3.x * w12.y;\n"
"    float we = w12.x * w3.y;\n"
"    float3 r = History.SampleLevel(LinearClamp, float2(t12.x, t0.y), 0).rgb * wa\n"
"             + History.SampleLevel(LinearClamp, float2(t0.x, t12.y), 0).rgb * wb\n"
"             + History.SampleLevel(LinearClamp, float2(t12.x, t12.y), 0).rgb * wc\n"
"             + History.SampleLevel(LinearClamp, float2(t3.x, t12.y), 0).rgb * wd\n"
"             + History.SampleLevel(LinearClamp, float2(t12.x, t3.y), 0).rgb * we;\n"
"    return max(r / (wa + wb + wc + wd + we), 0.0);\n"
"}\n"
"\n"
"[numthreads(8, 8, 1)]\n"
"void main(uint3 id : SV_DispatchThreadID)\n"
"{\n"
"    if (id.x >= (uint)OutSize.x || id.y >= (uint)OutSize.y)\n"
"        return;\n"
"    float2 uv = (float2(id.xy) + 0.5) * OutSize.zw;\n"
"    float2 p = uv * InRect.zw;\n"
"    float2 base = floor(p + Jitter);\n"
"    int2 maxTc = int2(InRect.zw) - 1;\n"
"    int2 origin = int2(InRect.xy);\n"
"    float2 KernelScale = OutSize.xy / InRect.zw;   // weigh samples by distance in output pixels\n"
"    float3 sum = 0.0;\n"
"    float wsum = 0.0;\n"
"    float wmax = 0.0;\n"
"    float3 m1 = 0.0;\n"
"    float3 m2 = 0.0;\n"
"    float3 mn = 1e9;\n"
"    float3 mx = -1e9;\n"
"    float2 motion = 0.0;\n"
"    float best = -1.0;\n"
"    [unroll] for (int y = -1; y <= 1; y++)\n"
"    {\n"
"        [unroll] for (int x = -1; x <= 1; x++)\n"
"        {\n"
"            float2 t = base + float2(x, y);\n"
"            int2 tc = clamp(int2(t), int2(0, 0), maxTc) + origin;\n"
"            float3 c = max(InColor.Load(int4(tc, 0, 0)).rgb, 0.0);\n"
"            float2 d = (t + 0.5 - Jitter - p) * KernelScale;\n"
"            float w = exp(-2.29 * dot(d, d));\n"
"            sum += c * w;\n"
"            wsum += w;\n"
"            wmax = max(wmax, w);\n"
"            float3 yc = ToYCoCg(c);\n"
"            m1 += yc;\n"
"            m2 += yc * yc;\n"
"            mn = min(mn, yc);\n"
"            mx = max(mx, yc);\n"
"            float2 mv = InMotion.Load(int4(tc, 0, 0));\n"
"            float l = dot(mv, mv);\n"
"            if (l > best)\n"
"            {\n"
"                best = l;\n"
"                motion = mv;\n"
"            }\n"
"        }\n"
"    }\n"
"    float3 mean = m1 / 9.0;\n"
"    float3 sd = sqrt(max(m2 / 9.0 - mean * mean, 0.0));\n"
"    float3 cur = ToYCoCg(sum / max(wsum, 1e-4));\n"
"    cur = clamp(cur + Sharpness * (cur - mean), mn, mx);\n"
"    motion *= MotionValid;\n"
"    float2 prevUv = uv - motion;\n"
"    float3 result = cur;\n"
"    if (Reset < 0.5 && all(prevUv >= 0.0) && all(prevUv <= 1.0))\n"
"    {\n"
"        float3 hist = ToYCoCg(HistoryCatmullRom(prevUv));\n"
"        float3 lo = max(mn, mean - 1.25 * sd);\n"
"        float3 hi = min(mx, mean + 1.25 * sd);\n"
"        hist = clamp(hist, lo, hi);\n"
"        float speed = length(motion * OutSize.xy);\n"
"        float alpha = saturate(lerp(0.04, 0.3, wmax) + speed * 0.02);\n"
"        result = lerp(hist, cur, alpha);\n"
"    }\n"
"    float3 rgb = max(FromYCoCg(result), 0.0);\n"
"    Output[id.xy] = float4(rgb, 1.0);\n"
"    Display[id.xy] = float4(EncodeSrgb > 0.5 ? ToSrgb(rgb) : rgb, 1.0);\n"
"}\n";

typedef struct
{
    float InRect[4];
    float OutSize[4];
    float Jitter[2];
    float Sharpness;
    float Reset;
    float MotionValid;
    float EncodeSrgb;
    float Pad[2];
} Params; /* 48 bytes, matches cbuffer Params */

/* What TwistyFPS.dll sends with each plugin event (UpscalerPass.FrameInputs). */
typedef struct
{
    void* motionTex;  /* ID3D11Texture2D* of TwistyFPS's persistent copy of URP's motion vectors, or 0 */
    float jitterX;    /* texture-space sample offset, input pixels */
    float jitterY;
    float scale;      /* input size / output size (<= 1): the game's eye scale over its own unmodded eye scale */
    float sharpness;
    int flags;        /* bit 0: reset history, bit 1: motion vectors valid */
    int pad;
} FrameInputs;

/* ---- State -------------------------------------------------------------------------------------------------- */

enum Reason
{
    R_NONE = 0, R_DISABLED, R_NOT_READY, R_NOT_D3D11, R_FLAGS, R_MSAA, R_BOUNDS, R_FORMAT, R_CREATE, R_NO_INPUTS, R_EYE,
    R_MEMORY,
};

typedef struct
{
    void* hist[2];     /* ping-pong RGBA16F history (linear light) */
    void* histSrv[2];
    void* histUav[2];
    void* out;         /* the submitted picture, in the game's format family (runtimes copy it during Submit) */
    void* outUav;
    int outFmt;        /* the input format these were made for */
    UINT outW, outH;
    UINT candW, candH; /* a new output size must hold for a few frames before textures are re-made */
    int candFrames;
    int cur;           /* index of the latest output (next frame's history) */
    int historyValid;
    void* inTex[4];    /* views of the submitted textures (the game may rotate through a few) */
    void* inView[4];
    int inSlice[4], inFmt[4];
    int inNext;
    void* inSrv;       /* this frame's view */
    unsigned lastSeq;
} Eye;

static void* g_dev;
static void* g_ctx;
static void* g_cs;
static void* g_cb;
static void* g_sampler;
static void* g_adapter3;      /* IDXGIAdapter3, or 0 when the budget can't be queried */
static unsigned g_memRetry;   /* submits to wait before checking the budget again after a refusal */
static UINT g_maxSubmitPx;    /* largest picture the runtime has been given, in pixels */
static volatile int g_ready;
static volatile int g_enabled;
static volatile int g_hooked;

static void** g_slot;
static PFN_Submit g_origSubmit;

static Eye g_eye[2];
static FrameInputs g_in;
static unsigned g_seq;
static void* g_motionTex;
static void* g_motionSrv[2];
static UINT g_motionW, g_motionH, g_motionArray;

static volatile int g_statUpscaled, g_statPassed, g_statReason, g_inW, g_inH, g_outW, g_outH, g_inFmt, g_inArray;
static volatile int g_freeMb = -1, g_needMb;
static char g_status[1024];

/* ---- Small string helpers (no CRT) ----------------------------------------------------------------------- */

static int StrLen(const char* s) { int n = 0; while (s[n]) n++; return n; }

static void StatusSet(const char* s)
{
    int i = 0;
    for (; s[i] && i < (int)sizeof(g_status) - 1; i++)
        g_status[i] = s[i];
    g_status[i] = 0;
}

static void StatusAppend(const char* s)
{
    int n = StrLen(g_status);
    for (int i = 0; s[i] && n < (int)sizeof(g_status) - 1; i++)
        g_status[n++] = s[i];
    g_status[n] = 0;
}

static void StatusAppendHex(unsigned v)
{
    char b[11] = "0x00000000";
    for (int i = 0; i < 8; i++)
    {
        unsigned d = (v >> (28 - 4 * i)) & 0xF;
        b[2 + i] = (char)(d < 10 ? '0' + d : 'a' + d - 10);
    }
    StatusAppend(b);
}

/* ---- Format helpers ------------------------------------------------------------------------------------------ */

/* Shader-readable view format for a colour texture. *linear is set when the view yields linear light. */
static int ColorViewFormat(int f, int* linear)
{
    switch (f)
    {
    case FMT_R8G8B8A8_TYPELESS: case FMT_R8G8B8A8_UNORM_SRGB: *linear = 1; return FMT_R8G8B8A8_UNORM_SRGB;
    case FMT_B8G8R8A8_TYPELESS: case FMT_B8G8R8A8_UNORM_SRGB: *linear = 1; return FMT_B8G8R8A8_UNORM_SRGB;
    case FMT_B8G8R8X8_TYPELESS: case FMT_B8G8R8X8_UNORM_SRGB: *linear = 1; return FMT_B8G8R8X8_UNORM_SRGB;
    case FMT_R8G8B8A8_UNORM: *linear = 0; return FMT_R8G8B8A8_UNORM;
    case FMT_B8G8R8A8_UNORM: *linear = 0; return FMT_B8G8R8A8_UNORM;
    case FMT_B8G8R8X8_UNORM: *linear = 0; return FMT_B8G8R8X8_UNORM;
    case FMT_R10G10B10A2_TYPELESS: case FMT_R10G10B10A2_UNORM: *linear = 0; return FMT_R10G10B10A2_UNORM;
    case FMT_R16G16B16A16_TYPELESS: case FMT_R16G16B16A16_FLOAT: *linear = 1; return FMT_R16G16B16A16_FLOAT;
    case FMT_R32G32B32A32_TYPELESS: case FMT_R32G32B32A32_FLOAT: *linear = 1; return FMT_R32G32B32A32_FLOAT;
    case FMT_R11G11B10_FLOAT: *linear = 1; return FMT_R11G11B10_FLOAT;
    default: return 0;
    }
}

static int MotionViewFormat(int f)
{
    switch (f)
    {
    case FMT_R16G16_TYPELESS: case FMT_R16G16_FLOAT: return FMT_R16G16_FLOAT;
    case FMT_R32G32_TYPELESS: case FMT_R32G32_FLOAT: return FMT_R32G32_FLOAT;
    default: return 0;
    }
}

static HRESULT CreateSliceSrv(void* tex, int format, UINT slice, void** out)
{
    SrvDesc d;
    memset(&d, 0, sizeof d);
    d.Format = format;
    d.ViewDimension = SRV_TEXTURE2DARRAY;
    d.u[0] = 0;      /* MostDetailedMip */
    d.u[1] = 1;      /* MipLevels */
    d.u[2] = slice;  /* FirstArraySlice */
    d.u[3] = 1;      /* ArraySize */
    return DevCreateSrv(g_dev, tex, &d, out);
}

/* ---- Per-eye resources ---------------------------------------------------------------------------------------- */

static void ReleaseEyeOutputs(Eye* e)
{
    RELEASE(e->outUav);
    RELEASE(e->out);
    for (int i = 0; i < 2; i++)
    {
        RELEASE(e->histUav[i]);
        RELEASE(e->histSrv[i]);
        RELEASE(e->hist[i]);
    }
    e->outW = e->outH = 0;
    e->outFmt = 0;
    e->historyValid = 0;
}

/* The submitted texture's format for a game texture format: the same family, typeless where the game's view may be
 * sRGB (a UAV can't be sRGB), and the view the shader writes. 0 = unsupported. */
static int DisplayFormat(int in, int* uavFormat)
{
    switch (in)
    {
    case FMT_R8G8B8A8_TYPELESS: case FMT_R8G8B8A8_UNORM: case FMT_R8G8B8A8_UNORM_SRGB:
        *uavFormat = FMT_R8G8B8A8_UNORM; return FMT_R8G8B8A8_TYPELESS;
    case FMT_B8G8R8A8_TYPELESS: case FMT_B8G8R8A8_UNORM: case FMT_B8G8R8A8_UNORM_SRGB:
        *uavFormat = FMT_B8G8R8A8_UNORM; return FMT_B8G8R8A8_TYPELESS;
    case FMT_R10G10B10A2_TYPELESS: case FMT_R10G10B10A2_UNORM:
        *uavFormat = FMT_R10G10B10A2_UNORM; return FMT_R10G10B10A2_TYPELESS;
    case FMT_R16G16B16A16_TYPELESS: case FMT_R16G16B16A16_FLOAT:
        *uavFormat = FMT_R16G16B16A16_FLOAT; return FMT_R16G16B16A16_TYPELESS;
    case FMT_R32G32B32A32_TYPELESS: case FMT_R32G32B32A32_FLOAT:
        *uavFormat = FMT_R32G32B32A32_FLOAT; return FMT_R32G32B32A32_TYPELESS;
    case FMT_R11G11B10_FLOAT:
        *uavFormat = FMT_R11G11B10_FLOAT; return FMT_R11G11B10_FLOAT;
    default:
        return 0;
    }
}

static HRESULT CreateTarget(UINT w, UINT h, int format, int uavFormat, int withSrv, void** tex, void** srv, void** uav)
{
    TexDesc d;
    memset(&d, 0, sizeof d);
    d.Width = w;
    d.Height = h;
    d.MipLevels = 1;
    d.ArraySize = 1;
    d.Format = format;
    d.SampleCount = 1;
    d.Usage = USAGE_DEFAULT;
    d.BindFlags = BIND_SHADER_RESOURCE | BIND_UNORDERED_ACCESS | BIND_RENDER_TARGET;
    HRESULT hr = DevCreateTexture2D(g_dev, &d, tex);
    if (hr < 0)
        return hr;

    UavDesc u;
    memset(&u, 0, sizeof u);
    u.Format = uavFormat;
    u.ViewDimension = UAV_TEXTURE2D;
    hr = DevCreateUav(g_dev, *tex, &u, uav);
    if (hr < 0 || !withSrv)
        return hr;

    SrvDesc s;
    memset(&s, 0, sizeof s);
    s.Format = uavFormat;
    s.ViewDimension = SRV_TEXTURE2D;
    s.u[1] = 1; /* MipLevels */
    return DevCreateSrv(g_dev, *tex, &s, srv);
}

/* Free device memory in MB from the DXGI budget, or -1 when it can't be queried. */
static int FreeVideoMemoryMb(void)
{
    VideoMemoryInfo info;
    if (!g_adapter3 || DxgiQueryMemory(g_adapter3, &info) < 0 || info.Budget == 0)
        return -1;
    if (info.CurrentUsage >= info.Budget)
        return 0;
    return (int)((info.Budget - info.CurrentUsage) >> 20);
}

/* Makes (or keeps) this eye's textures at w x h. Before allocating, checks there is room for them, for the other eye
 * if it still needs the same, for a runtime swapchain if the picture is bigger than any submitted so far, and for a
 * margin. Returns 0 (pass through) when there isn't. */
static int EnsureEyeOutputs(Eye* e, Eye* other, UINT w, UINT h, int inFormat)
{
    if (e->out && e->outW == w && e->outH == h && e->outFmt == inFormat)
        return 1;

    ReleaseEyeOutputs(e);
    if (g_memRetry)
    {
        g_memRetry--;
        return -1; /* still waiting after a refusal */
    }
    int uavFormat = 0;
    int format = DisplayFormat(inFormat, &uavFormat);
    if (!format)
        return 0;

    unsigned long long px = (unsigned long long)w * h;
    int eyes = (other->out && other->outW == w && other->outH == h && other->outFmt == inFormat) ? 1 : 2;
    unsigned long long need = eyes * px * (8 + 8 + 4);   /* two RGBA16F history textures and the picture */
    if (px > g_maxSubmitPx)
        need += px * 4 * 2 * 3;                          /* a runtime swapchain: 2 eyes, about 3 images, 8-bit */
    g_needMb = (int)(need >> 20) + TU_MEMORY_MARGIN_MB;  /* margin for the game and the runtime */
    g_freeMb = FreeVideoMemoryMb();
    if (g_freeMb >= 0 && g_freeMb < g_needMb)
    {
        g_memRetry = 600;                                /* about 5 s at 120 submits a second */
        return -1;
    }

    for (int i = 0; i < 2; i++)
    {
        if (CreateTarget(w, h, FMT_R16G16B16A16_FLOAT, FMT_R16G16B16A16_FLOAT, 1, &e->hist[i], &e->histSrv[i], &e->histUav[i]) < 0)
        {
            ReleaseEyeOutputs(e);
            return 0;
        }
    }
    if (CreateTarget(w, h, format, uavFormat, 0, &e->out, 0, &e->outUav) < 0)
    {
        ReleaseEyeOutputs(e);
        return 0;
    }
    e->outW = w;
    e->outH = h;
    e->outFmt = inFormat;
    e->cur = 0;
    e->historyValid = 0;
    return 1;
}

static int EnsureEyeInput(Eye* e, void* tex, int slice, int viewFormat)
{
    for (int i = 0; i < 4; i++)
    {
        if (e->inView[i] && e->inTex[i] == tex && e->inSlice[i] == slice && e->inFmt[i] == viewFormat)
        {
            e->inSrv = e->inView[i];
            return 1;
        }
    }
    int i = e->inNext;
    e->inNext = (i + 1) & 3;
    RELEASE(e->inView[i]);
    e->inTex[i] = 0;
    e->inSrv = 0;
    if (CreateSliceSrv(tex, viewFormat, (UINT)slice, &e->inView[i]) < 0)
        return 0;
    e->inTex[i] = tex;
    e->inSlice[i] = slice;
    e->inFmt[i] = viewFormat;
    e->inSrv = e->inView[i];
    return 1;
}

/* Motion vectors: TwistyFPS keeps a persistent copy, so its pointer changes only when the eye size does. */
static void EnsureMotion(void* tex)
{
    if (tex == g_motionTex)
        return;
    RELEASE(g_motionSrv[0]);
    RELEASE(g_motionSrv[1]);
    g_motionTex = 0;
    g_motionW = g_motionH = g_motionArray = 0;
    if (!tex)
        return;

    TexDesc d;
    TexGetDesc(tex, &d);
    int f = MotionViewFormat(d.Format);
    if (!f || d.SampleCount != 1)
        return;
    for (UINT i = 0; i < 2 && i < d.ArraySize; i++)
    {
        if (CreateSliceSrv(tex, f, i, &g_motionSrv[i]) < 0)
        {
            RELEASE(g_motionSrv[0]);
            RELEASE(g_motionSrv[1]);
            return;
        }
    }
    g_motionTex = tex;
    g_motionW = d.Width;
    g_motionH = d.Height;
    g_motionArray = d.ArraySize;
}

/* ---- The Submit hook -------------------------------------------------------------------------------------------- */

static int Pass(void* self, int eye, const VRTexture* tex, const VRBounds* bounds, int flags, int reason)
{
    if (tex && tex->handle && tex->eType == TEXTURE_DIRECTX)
    {
        TexDesc d;
        TexGetDesc(tex->handle, &d);
        if (d.Width * d.Height > g_maxSubmitPx)
            g_maxSubmitPx = d.Width * d.Height;
    }
    g_statReason = reason;
    g_statPassed++;
    if (eye >= 0 && eye < 2)
        g_eye[eye].historyValid = 0;
    return g_origSubmit(self, eye, tex, bounds, flags);
}

static UINT RoundU(float v) { return (UINT)(v + 0.5f); }

static int HookSubmit(void* self, int eye, const VRTexture* tex, const VRBounds* bounds, int flags)
{
    if (!g_enabled)
        return Pass(self, eye, tex, bounds, flags, R_DISABLED);
    if (!g_ready)
        return Pass(self, eye, tex, bounds, flags, R_NOT_READY);
    if (eye < 0 || eye > 1)
        return Pass(self, eye, tex, bounds, flags, R_EYE);
    if (!tex || !tex->handle || tex->eType != TEXTURE_DIRECTX)
        return Pass(self, eye, tex, bounds, flags, R_NOT_D3D11);
    if (flags & ~(SUBMIT_TEXTURE_WITH_POSE | SUBMIT_LENS_DISTORTION_APPLIED))
        return Pass(self, eye, tex, bounds, flags, R_FLAGS);

    Eye* e = &g_eye[eye];
    if (e->lastSeq == g_seq)
        return Pass(self, eye, tex, bounds, flags, R_NO_INPUTS); /* no frame data from TwistyFPS for this frame */
    e->lastSeq = g_seq;

    TexDesc d;
    TexGetDesc(tex->handle, &d);
    g_inFmt = d.Format;
    g_inArray = (int)d.ArraySize;
    if (d.SampleCount != 1)
        return Pass(self, eye, tex, bounds, flags, R_MSAA);

    int linear = 0;
    int viewFormat = ColorViewFormat(d.Format, &linear);
    if (!viewFormat)
        return Pass(self, eye, tex, bounds, flags, R_FORMAT);

    /* Input rectangle; a flipped axis (min > max) is kept flipped on the way out. */
    float u0 = 0.0f, v0 = 0.0f, u1 = 1.0f, v1 = 1.0f;
    if (bounds)
    {
        u0 = bounds->uMin; v0 = bounds->vMin; u1 = bounds->uMax; v1 = bounds->vMax;
    }
    int flipU = u0 > u1, flipV = v0 > v1;
    float ul = flipU ? u1 : u0, uh = flipU ? u0 : u1;
    float vl = flipV ? v1 : v0, vh = flipV ? v0 : v1;
    if (ul < 0.0f || vl < 0.0f || uh > 1.0f || vh > 1.0f)
        return Pass(self, eye, tex, bounds, flags, R_BOUNDS);
    UINT inX = RoundU(ul * d.Width), inY = RoundU(vl * d.Height);
    UINT inW = RoundU((uh - ul) * d.Width), inH = RoundU((vh - vl) * d.Height);
    if (inW < 16 || inH < 16)
        return Pass(self, eye, tex, bounds, flags, R_BOUNDS);

    /* Output = the game's own unmodded size. A changed size must hold for 4 frames before textures are re-made, so a
     * frame where the render scale changed but the eye texture hasn't yet can't ask for a huge picture. */
    float scale = g_in.scale;
    if (!(scale >= 0.25f && scale <= 1.0f))
        scale = 1.0f;
    UINT outW = RoundU(inW / scale), outH = RoundU(inH / scale);
    if (outW > 8192 || outH > 8192)
        return Pass(self, eye, tex, bounds, flags, R_BOUNDS);
    if (e->out && e->outFmt == d.Format && (outW != e->outW || outH != e->outH))
    {
        if (outW == e->candW && outH == e->candH)
            e->candFrames++;
        else
        {
            e->candW = outW;
            e->candH = outH;
            e->candFrames = 1;
        }
        if (e->candFrames < 4)
        {
            outW = e->outW;
            outH = e->outH;
        }
    }

    int slice = d.ArraySize > 1 ? eye : 0;
    int made = EnsureEyeOutputs(e, &g_eye[eye ^ 1], outW, outH, d.Format);
    if (made < 0)
        return Pass(self, eye, tex, bounds, flags, R_MEMORY);
    if (!made || !EnsureEyeInput(e, tex->handle, slice, viewFormat))
        return Pass(self, eye, tex, bounds, flags, R_CREATE);

    EnsureMotion((g_in.flags & 2) ? g_in.motionTex : 0);
    void* motionSrv = g_motionArray > (UINT)slice ? g_motionSrv[slice] : (g_motionArray == 1 ? g_motionSrv[0] : 0);
    int motionValid = motionSrv && g_motionW == d.Width && g_motionH == d.Height;
    if (!motionValid)
        motionSrv = e->inSrv; /* any bound view: the shader multiplies the motion by MotionValid = 0 */

    Params p;
    p.InRect[0] = (float)inX;
    p.InRect[1] = (float)inY;
    p.InRect[2] = (float)inW;
    p.InRect[3] = (float)inH;
    p.OutSize[0] = (float)outW;
    p.OutSize[1] = (float)outH;
    p.OutSize[2] = 1.0f / (float)outW;
    p.OutSize[3] = 1.0f / (float)outH;
    p.Jitter[0] = g_in.jitterX;
    p.Jitter[1] = g_in.jitterY;
    p.Sharpness = g_in.sharpness;
    p.Reset = (!e->historyValid || (g_in.flags & 1)) ? 1.0f : 0.0f;
    p.MotionValid = motionValid ? 1.0f : 0.0f;
    p.EncodeSrgb = linear && (d.Format == FMT_R8G8B8A8_TYPELESS || d.Format == FMT_R8G8B8A8_UNORM_SRGB
        || d.Format == FMT_B8G8R8A8_TYPELESS || d.Format == FMT_B8G8R8A8_UNORM_SRGB) ? 1.0f : 0.0f;
    p.Pad[0] = p.Pad[1] = 0.0f;

    Mapped m;
    if (CtxMap(g_ctx, g_cb, &m) < 0)
        return Pass(self, eye, tex, bounds, flags, R_CREATE);
    memcpy(m.pData, &p, sizeof p);
    CtxUnmap(g_ctx, g_cb);

    /* Save the compute state Unity may have bound, run, put it back. */
    void* oldCs = 0;
    void* oldSrv[3] = { 0, 0, 0 };
    void* oldUav[2] = { 0, 0 };
    void* oldCb[1] = { 0 };
    void* oldSampler[1] = { 0 };
    CtxCSGetShader(g_ctx, &oldCs);
    CtxCSGetSrvs(g_ctx, 3, oldSrv);
    CtxCSGetUavs(g_ctx, 2, oldUav);
    CtxCSGetCbs(g_ctx, 1, oldCb);
    CtxCSGetSamplers(g_ctx, 1, oldSampler);

    int write = e->cur ^ 1;
    void* srvs[3] = { e->inSrv, motionSrv, e->histSrv[e->cur] };
    void* uavs[2] = { e->histUav[write], e->outUav };
    void* cbs[1] = { g_cb };
    void* samplers[1] = { g_sampler };
    CtxCSSetShader(g_ctx, g_cs);
    CtxCSSetSrvs(g_ctx, 3, srvs);
    CtxCSSetUavs(g_ctx, 2, uavs);
    CtxCSSetCbs(g_ctx, 1, cbs);
    CtxCSSetSamplers(g_ctx, 1, samplers);
    CtxDispatch(g_ctx, (outW + 7) / 8, (outH + 7) / 8, 1);

    void* nullUav[2] = { 0, 0 };
    CtxCSSetUavs(g_ctx, 2, nullUav);
    CtxCSSetShader(g_ctx, oldCs);
    CtxCSSetSrvs(g_ctx, 3, oldSrv);
    CtxCSSetUavs(g_ctx, 2, oldUav);
    CtxCSSetCbs(g_ctx, 1, oldCb);
    CtxCSSetSamplers(g_ctx, 1, oldSampler);
    Release(oldCs);
    for (int i = 0; i < 3; i++)
        Release(oldSrv[i]);
    Release(oldUav[0]);
    Release(oldUav[1]);
    Release(oldCb[0]);
    Release(oldSampler[0]);

    e->cur = write;
    e->historyValid = 1;

    /* The picture is in the game's own format family and encoding, so it keeps the game's colour space. */
    int colorSpace = tex->eColorSpace;
    VRBounds full;
    full.uMin = flipU ? 1.0f : 0.0f;
    full.uMax = flipU ? 0.0f : 1.0f;
    full.vMin = flipV ? 1.0f : 0.0f;
    full.vMax = flipV ? 0.0f : 1.0f;

    if (outW * outH > g_maxSubmitPx)
        g_maxSubmitPx = outW * outH;
    g_statUpscaled++;
    g_statReason = R_NONE;
    g_inW = (int)inW;
    g_inH = (int)inH;
    g_outW = (int)outW;
    g_outH = (int)outH;

    if (flags & SUBMIT_TEXTURE_WITH_POSE)
    {
        VRTextureWithPose t = *(const VRTextureWithPose*)tex;
        t.t.handle = e->out;
        t.t.eColorSpace = colorSpace;
        return g_origSubmit(self, eye, &t.t, &full, flags);
    }
    VRTexture t = *tex;
    t.handle = e->out;
    t.eColorSpace = colorSpace;
    return g_origSubmit(self, eye, &t, &full, flags);
}

/* ---- Plugin event (render thread) ------------------------------------------------------------------------------ */

static void OnRenderEvent(int eventId, void* data)
{
    if (eventId != 1 || !data)
        return;
    g_in = *(const FrameInputs*)data;
    g_seq++;
}

/* ---- Exports -------------------------------------------------------------------------------------------------- */

API int TU_ApiVersion(void) { return 2; }

API const char* TU_Version(void) { return "1.1.2"; }

/* Compiles the shader and creates the fixed resources on the game's device (taken from any of its textures).
 * Device creation calls are free-threaded, so this runs on Unity's main thread. 0 = ok. */
API int TU_Init(void* anyTexture)
{
    if (g_ready)
        return 0;
    if (!anyTexture)
    {
        StatusSet("No texture to find the game's D3D11 device.");
        return 1;
    }

    void* dev = TexDevice(anyTexture);
    if (!dev)
    {
        StatusSet("The game's texture has no D3D11 device (is the game running on D3D11?).");
        return 2;
    }

    HMODULE compiler = LoadLibraryA("d3dcompiler_47.dll");
    PFN_D3DCompile compile = compiler ? (PFN_D3DCompile)GetProcAddress(compiler, "D3DCompile") : 0;
    if (!compile)
    {
        Release(dev);
        StatusSet("d3dcompiler_47.dll (part of Windows) was not found.");
        return 3;
    }

    void* code = 0;
    void* errors = 0;
    HRESULT hr = compile(k_shader, sizeof k_shader - 1, "TwistyUpscaler", 0, 0, "main", "cs_5_0", 1u << 15, 0, &code, &errors);
    if (hr < 0 || !code)
    {
        StatusSet("Shader compile failed: ");
        if (errors)
            StatusAppend((const char*)BlobData(errors));
        else
            StatusAppendHex((unsigned)hr);
        Release(errors);
        Release(code);
        Release(dev);
        return 4;
    }
    Release(errors);

    void* cs = 0;
    hr = DevCreateCs(dev, BlobData(code), BlobSize(code), &cs);
    Release(code);
    if (hr < 0)
    {
        Release(dev);
        StatusSet("CreateComputeShader failed: ");
        StatusAppendHex((unsigned)hr);
        return 5;
    }

    BufferDesc b;
    memset(&b, 0, sizeof b);
    b.ByteWidth = sizeof(Params);
    b.Usage = USAGE_DYNAMIC;
    b.BindFlags = BIND_CONSTANT_BUFFER;
    b.CPUAccessFlags = CPU_ACCESS_WRITE;
    void* cb = 0;
    SamplerDesc s;
    memset(&s, 0, sizeof s);
    s.Filter = 0x15; /* MIN_MAG_MIP_LINEAR */
    s.AddressU = s.AddressV = s.AddressW = 3; /* CLAMP */
    s.ComparisonFunc = 1; /* NEVER */
    s.MaxLOD = 3.402823466e+38f;
    void* sampler = 0;
    if (DevCreateBuffer(dev, &b, &cb) < 0 || DevCreateSampler(dev, &s, &sampler) < 0)
    {
        Release(cb);
        Release(sampler);
        Release(cs);
        Release(dev);
        StatusSet("Creating the constant buffer or sampler failed.");
        return 6;
    }

    void* dxgiDevice = 0;
    void* adapter = 0;
    if (QueryInterface(dev, &IID_DXGIDevice, &dxgiDevice) >= 0 && DxgiGetAdapter(dxgiDevice, &adapter) >= 0)
        QueryInterface(adapter, &IID_DXGIAdapter3, &g_adapter3);
    Release(adapter);
    Release(dxgiDevice);

    void* ctx = 0;
    DevGetContext(dev, &ctx);
    g_dev = dev;
    g_ctx = ctx;
    g_cs = cs;
    g_cb = cb;
    g_sampler = sampler;
    g_ready = 1;
    StatusSet("Ready.");
    return 0;
}

/* Installs the Submit hook on the game's IVRCompositor_026. 0 = ok. */
API int TU_Hook(void)
{
    if (g_hooked)
        return 0;

    HMODULE vr = GetModuleHandleA("openvr_api.dll");
    PFN_GetGenericInterface get = vr ? (PFN_GetGenericInterface)GetProcAddress(vr, "VR_GetGenericInterface") : 0;
    if (!get)
    {
        StatusSet("openvr_api.dll is not loaded (the game is not using SteamVR/OpenVR).");
        return 1;
    }

    int err = 0;
    void* compositor = get("IVRCompositor_026", &err);
    if (!compositor)
    {
        StatusSet("IVRCompositor_026 is not available (OpenVR error ");
        StatusAppendHex((unsigned)err);
        StatusAppend("). A game update may have changed its OpenVR version.");
        return 2;
    }

    void** slot = &VT(compositor)[SUBMIT_SLOT];
    if (*slot == (void*)HookSubmit)
    {
        g_hooked = 1;
        return 0;
    }

    DWORD old = 0;
    if (!VirtualProtect(slot, sizeof(void*), 0x04 /* PAGE_READWRITE */, &old))
    {
        StatusSet("Could not unprotect the compositor's vtable.");
        return 3;
    }
    g_origSubmit = (PFN_Submit)*slot;
    g_slot = slot;
    *slot = (void*)HookSubmit;
    DWORD unused = 0;
    VirtualProtect(slot, sizeof(void*), old, &unused);
    g_hooked = 1;
    StatusSet("Hooked IVRCompositor_026::Submit.");
    return 0;
}

API void TU_Unhook(void)
{
    if (!g_hooked || !g_slot)
        return;
    DWORD old = 0;
    if (VirtualProtect(g_slot, sizeof(void*), 0x04, &old))
    {
        *g_slot = (void*)g_origSubmit;
        DWORD unused = 0;
        VirtualProtect(g_slot, sizeof(void*), old, &unused);
        g_hooked = 0;
    }
}

API void TU_SetEnabled(int enabled) { g_enabled = enabled != 0; }

API void* TU_GetEventFunc(void) { return (void*)OnRenderEvent; }

/* [0] hooked, [1] frames upscaled, [2] frames passed through, [3] last pass-through reason (0 = upscaled),
 * [4..7] input w/h, output w/h, [8] input DXGI format, [9] input array size,
 * [10] free video memory at the last check (MB, -1 unknown), [11] what that check needed (MB). */
API void TU_GetStats(int* out, int count)
{
    int v[12] = { g_hooked, g_statUpscaled, g_statPassed, g_statReason, g_inW, g_inH, g_outW, g_outH, g_inFmt, g_inArray,
                  g_freeMb, g_needMb };
    for (int i = 0; i < count && i < 12; i++)
        out[i] = v[i];
}

API int TU_GetStatus(char* buffer, int length)
{
    if (!buffer || length <= 0)
        return 0;
    int i = 0;
    for (; g_status[i] && i < length - 1; i++)
        buffer[i] = g_status[i];
    buffer[i] = 0;
    return i;
}
