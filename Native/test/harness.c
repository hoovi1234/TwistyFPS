/* Drives TwistyUpscaler.dll the way TwistyFPS + Unity's OpenVR plugin would, on a real D3D11 device. */
typedef unsigned int UINT; typedef int HRESULT; typedef unsigned long long SIZE_T; typedef void* HMODULE;
#define VT(o) (*(void***)(o))
__declspec(dllimport) HMODULE __stdcall LoadLibraryA(const char*);
__declspec(dllimport) void* __stdcall GetProcAddress(HMODULE, const char*);
__declspec(dllimport) int __cdecl printf(const char*, ...);
__declspec(dllimport) void __stdcall ExitProcess(UINT);
__declspec(dllimport) HRESULT __stdcall D3D11CreateDevice(void*, int, void*, UINT, const int*, UINT, UINT, void**, int*, void**);
int _fltused = 0;
typedef struct { UINT Width, Height, MipLevels, ArraySize; int Format; UINT SampleCount, SampleQuality; int Usage; UINT BindFlags, CPUAccessFlags, MiscFlags; } TexDesc;
typedef struct { void* pData; UINT RowPitch, DepthPitch; } Mapped;
typedef struct { void* handle; int eType; int eColorSpace; } VRTexture;
typedef struct { void* motionTex; float jx, jy, scale, sharp; int flags, pad; } FrameInputs;

static HRESULT CreateTex(void* dev, TexDesc* d, void** out) { return ((HRESULT(*)(void*, TexDesc*, void*, void**))VT(dev)[5])(dev, d, 0, out); }
static void Update(void* ctx, void* res, UINT sub, const void* data, UINT pitch) { ((void(*)(void*, void*, UINT, void*, const void*, UINT, UINT))VT(ctx)[48])(ctx, res, sub, 0, data, pitch, 0); }
static void Copy(void* ctx, void* dst, void* src) { ((void(*)(void*, void*, void*))VT(ctx)[47])(ctx, dst, src); }
static HRESULT Map(void* ctx, void* r, Mapped* m) { return ((HRESULT(*)(void*, void*, UINT, int, UINT, Mapped*))VT(ctx)[14])(ctx, r, 0, 1, 0, m); }
static void Unmap(void* ctx, void* r) { ((void(*)(void*, void*, UINT))VT(ctx)[15])(ctx, r, 0); }
static void GetDesc(void* t, TexDesc* d) { ((void(*)(void*, TexDesc*))VT(t)[10])(t, d); }
static void CSSetSrvs(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**))VT(c)[67])(c, 0, n, v); }
static void CSGetSrvs(void* c, UINT n, void** v) { ((void (*)(void*, UINT, UINT, void**))VT(c)[105])(c, 0, n, v); }
static HRESULT CreateSrv(void* dev, void* res, void** out) { return ((HRESULT(*)(void*, void*, void*, void**))VT(dev)[7])(dev, res, 0, out); }

static float Half(unsigned short h) { unsigned e = (h >> 10) & 31, m = h & 1023; float v; if (e == 0) v = m / 1024.0f / 16384.0f; else { v = 1.0f + m / 1024.0f; int x = (int)e - 15; while (x > 0) { v *= 2; x--; } while (x < 0) { v /= 2; x++; } } return (h & 0x8000) ? -v : v; }
static float SrgbToLinear(float c) { /* good enough for a comparison: gamma 2.2 */ return c <= 0.04045f ? c / 12.92f : __builtin_powf((c + 0.055f) / 1.055f, 2.4f); }

/* Red channel of an output pixel in linear light, for the formats the helper submits. */
static float ReadRed(const Mapped* m, int fmt, unsigned x, unsigned y)
{
    const char* row = (const char*)m->pData + y * m->RowPitch;
    if (fmt == 10) return Half(((const unsigned short*)row)[x * 4]);
    return SrgbToLinear(((const unsigned char*)row)[x * 4] / 255.0f); /* 8-bit RGBA holding sRGB-encoded values */
}

#define IW 320
#define IH 288
static unsigned g_pix[IW * IH];

static int Run(void);
int mainCRTStartup(void) { ExitProcess((UINT)Run()); return 0; }
static int Run(void)
{
    HMODULE up = LoadLibraryA("TwistyUpscaler.dll");
    HMODULE fv = LoadLibraryA("openvr_api.dll");
    if (!up || !fv) { printf("load failed up=%p vr=%p\n", up, fv); return 1; }
    int (*Init)(void*) = GetProcAddress(up, "TU_Init");
    int (*Hook)(void) = GetProcAddress(up, "TU_Hook");
    void (*SetEnabled)(int) = GetProcAddress(up, "TU_SetEnabled");
    void* (*GetEvent)(void) = GetProcAddress(up, "TU_GetEventFunc");
    void (*Stats)(int*, int) = GetProcAddress(up, "TU_GetStats");
    int (*Status)(char*, int) = GetProcAddress(up, "TU_GetStatus");
    void* (*GGI)(const char*, int*) = GetProcAddress(fv, "VR_GetGenericInterface");
    void (*Last)(void**, int*, int*, int*, float*) = GetProcAddress(fv, "Fake_Last");
    int (*LinearSubmits)(void) = GetProcAddress(fv, "Fake_LinearSubmits");

    void *dev = 0, *ctx = 0; int fl = 0; int levels[1] = { 0xb000 };
    HRESULT hr = D3D11CreateDevice(0, 1, 0, 0, levels, 1, 7, &dev, &fl, &ctx);
    printf("D3D11CreateDevice hr=%x fl=%x\n", hr, fl);
    if (hr < 0) return 2;

    /* Eye texture like the game's: 2-slice array, typeless RGBA8 (sRGB content). Pattern: 1-px checker on the
       left half, a smooth gradient on the right half; slice 1 is the mirror image. */
    TexDesc d = { IW, IH, 1, 2, 27, 1, 0, 0, 0x8 | 0x20, 0, 0 };
    void* eyeTex = 0; hr = CreateTex(dev, &d, &eyeTex); printf("eye tex hr=%x\n", hr);
    for (int s = 0; s < 2; s++) {
        for (int y = 0; y < IH; y++) for (int x = 0; x < IW; x++) {
            int sx = s ? IW - 1 - x : x;
            unsigned v = sx < IW / 2 ? (((sx + y) & 1) ? 255u : 0u) : (unsigned)(sx * 255 / IW);
            g_pix[y * IW + x] = v | (v << 8) | (v << 16) | 0xff000000u;
        }
        Update(ctx, eyeTex, s, g_pix, IW * 4);
    }
    TexDesc md = { IW, IH, 1, 2, 34, 1, 0, 0, 0x8, 0, 0 };
    void* motion = 0; hr = CreateTex(dev, &md, &motion); printf("motion tex hr=%x\n", hr);
    for (int i = 0; i < IW * IH; i++) g_pix[i] = 0;
    Update(ctx, motion, 0, g_pix, IW * 4); Update(ctx, motion, 1, g_pix, IW * 4);

    char st[1024];
    int r = Init(eyeTex); Status(st, sizeof st); printf("TU_Init=%d status: %s\n", r, st);
    if (r) return 3;
    r = Hook(); Status(st, sizeof st); printf("TU_Hook=%d status: %s\n", r, st);
    if (r) return 4;
    SetEnabled(1);

    /* A dummy SRV bound to CS slot 0 must survive the hook (state save/restore). */
    void* dummy = 0; CreateSrv(dev, motion, &dummy); CSSetSrvs(ctx, 1, &dummy);

    int err = 0; void* comp = GGI("IVRCompositor_026", &err);
    int (*Submit)(void*, int, const VRTexture*, const void*, int) = VT(comp)[5];
    void (*Event)(int, void*) = GetEvent();
    VRTexture t = { eyeTex, 0, 0 };
    static const float jit[8][2] = { {0,-0.1667f}, {-0.25f,0.1111f}, {0.25f,-0.3889f}, {-0.375f,-0.0556f}, {0.125f,0.2778f}, {-0.125f,-0.2778f}, {0.375f,0.0556f}, {-0.4375f,0.3889f} };
    for (int f = 0; f < 24; f++) {
        FrameInputs in = { motion, jit[f & 7][0], jit[f & 7][1], 0.5f, 0.25f, 2 | (f == 0), 0 };
        Event(1, &in);
        Submit(comp, 0, &t, 0, 0);
        Submit(comp, 1, &t, 0, 0);
    }
    void* got[1] = { 0 }; CSGetSrvs(ctx, 1, got);
    printf("CS slot 0 restored: %s\n", got[0] == dummy ? "yes" : "NO");

    int s[12]; Stats(s, 12);
    printf("stats: hooked=%d upscaled=%d passed=%d reason=%d in=%dx%d out=%dx%d fmt=%d array=%d\n", s[0], s[1], s[2], s[3], s[4], s[5], s[6], s[7], s[8], s[9]);
    printf("video memory at the last allocation: %d MB free, %d MB needed\n", s[10], s[11]);
    void* outTex = 0; int cs = 0, calls = 0, eye = 0; float b[4];
    Last(&outTex, &cs, &calls, &eye, b);
    TexDesc od; GetDesc(outTex, &od);
    printf("last submit: calls=%d eye=%d tex=%s colorspace=%d (game's: %d) bounds=%.1f,%.1f,%.1f,%.1f out=%ux%u fmt=%d (game's: %d)\n", calls, eye, outTex == eyeTex ? "ORIGINAL (passed through)" : "ours", cs, t.eColorSpace, b[0], b[1], b[2], b[3], od.Width, od.Height, od.Format, d.Format);
    printf("linear-colorspace submits (xrizer panics on these): %d\n", LinearSubmits());
    if (outTex == eyeTex) return 5;

    /* Read back eye 1 (mirrored pattern) and compare the gradient half with the expected linear values. */
    TexDesc sd = od; sd.Usage = 3; sd.BindFlags = 0; sd.CPUAccessFlags = 0x20000;
    void* staging = 0; CreateTex(dev, &sd, &staging); Copy(ctx, staging, outTex);
    Mapped m; hr = Map(ctx, staging, &m);
    double errSum = 0; int n = 0; float maxErr = 0;
    float checkerMean = 0; int cn = 0;
    for (UINT y = 8; y < od.Height - 8; y++) for (UINT x = 8; x < od.Width - 8; x++) {
        float r0 = ReadRed(&m, od.Format, x, y);
        float ix = (x + 0.5f) * IW / od.Width - 0.5f;        /* input x for this output pixel */
        int srcx = IW - 1 - (int)(ix + 0.5f);                 /* slice 1 is mirrored */
        if (srcx >= IW / 2 + 4) {                             /* gradient region */
            float expect = SrgbToLinear((float)(srcx * 255 / IW) / 255.0f);
            float e = r0 - expect; if (e < 0) e = -e; errSum += e; n++; if (e > maxErr) maxErr = e;
        } else if (srcx < IW / 2 - 4) { checkerMean += r0; cn++; }
    }
    Unmap(ctx, staging);
    printf("gradient: mean abs error %.4f, max %.4f over %d px (linear units)\n", errSum / n, maxErr, n);

    /* Detail test: a pattern finer than the input grid, sampled with this frame's jitter exactly where the
       helper assumes (texel i holds the scene at i + 0.5 - jitter, in input pixels). After 16 frames the output
       should be closer to the true full-res pattern than a bilinear upscale of one unjittered frame. */
    {
        __declspec(dllimport) float __cdecl sinf(float);
        static const float hj[16][2] = { {0.0f,-0.1667f},{-0.25f,0.1111f},{0.25f,-0.3889f},{-0.375f,-0.0556f},{0.125f,0.2778f},{-0.125f,-0.2778f},{0.375f,0.0556f},{-0.4375f,0.3889f},
                                          {0.0625f,-0.4630f},{-0.1875f,-0.0185f},{0.3125f,0.2593f},{-0.3125f,-0.3148f},{0.1875f,0.1481f},{-0.0625f,-0.1296f},{0.4375f,0.4259f},{-0.46875f,-0.2407f} };
        float baseErr = 0, upErr = 0; int cnt = 0;
        for (int f = 0; f < 33; f++) {
            float jx = f < 32 ? hj[f & 15][0] : 0.0f, jy = f < 32 ? hj[f & 15][1] : 0.0f;
            for (int sl = 0; sl < 2; sl++) {
                for (int y = 0; y < IH; y++) for (int x = 0; x < IW; x++) {
                    float ox = (x + 0.5f - jx) * 2.0f, oy = (y + 0.5f - jy) * 2.0f;   /* output-space position */
                    float g = 0.5f + 0.45f * sinf(ox * 1.1f) * sinf(oy * 0.9f);
                    float srgb = g <= 0.0031308f ? g * 12.92f : 1.055f * __builtin_powf(g, 1.0f / 2.4f) - 0.055f;
                    unsigned v = (unsigned)(srgb * 255.0f + 0.5f);
                    g_pix[y * IW + x] = v | (v << 8) | (v << 16) | 0xff000000u;
                }
                Update(ctx, eyeTex, sl, g_pix, IW * 4);
            }
            if (f == 32) break;   /* frame 16 is the unjittered frame for the bilinear baseline */
            FrameInputs in = { motion, jx, jy, 0.5f, 0.0f, 2 | (f == 0), 0 };
            Event(1, &in);
            Submit(comp, 0, &t, 0, 0);
            Submit(comp, 1, &t, 0, 0);
        }
        Last(&outTex, &cs, &calls, &eye, b);
        Copy(ctx, staging, outTex);
        Map(ctx, staging, &m);
        /* Bilinear baseline from the unjittered frame now in g_pix. */
        for (UINT y = 16; y < od.Height - 16; y++) for (UINT x = 16; x < od.Width - 16; x++) {
            float truth = 0.5f + 0.45f * sinf((x + 0.5f) * 1.1f) * sinf((y + 0.5f) * 0.9f);
            float up = ReadRed(&m, od.Format, x, y);
            float ix = (x + 0.5f) / 2.0f - 0.5f, iy = (y + 0.5f) / 2.0f - 0.5f;
            int x0 = (int)ix, y0 = (int)iy; float fx = ix - x0, fy = iy - y0;
            float c00 = SrgbToLinear((g_pix[y0 * IW + x0] & 255) / 255.0f), c10 = SrgbToLinear((g_pix[y0 * IW + x0 + 1] & 255) / 255.0f);
            float c01 = SrgbToLinear((g_pix[(y0 + 1) * IW + x0] & 255) / 255.0f), c11 = SrgbToLinear((g_pix[(y0 + 1) * IW + x0 + 1] & 255) / 255.0f);
            float bl = (c00 * (1 - fx) + c10 * fx) * (1 - fy) + (c01 * (1 - fx) + c11 * fx) * fy;
            float e1 = up - truth, e2 = bl - truth;
            upErr += e1 < 0 ? -e1 : e1; baseErr += e2 < 0 ? -e2 : e2; cnt++;
        }
        Unmap(ctx, staging);
        printf("detail: temporal upscale mean error %.4f vs bilinear %.4f (lower is better)\n", upErr / cnt, baseErr / cnt);
    }
    printf("checker: mean %.3f (a 1-px checker should average ~0.5 in linear light)\n", checkerMean / cn);
    return 0;
}
