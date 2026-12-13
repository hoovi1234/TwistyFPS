/* Fake openvr_api.dll: VR_GetGenericInterface("IVRCompositor_026") returns an object whose slot 5 records Submit. */
typedef struct { void* handle; int eType; int eColorSpace; } VRTexture;
typedef struct { float uMin, vMin, uMax, vMax; } VRBounds;
int _fltused = 0;
static int g_calls; static void* g_handle; static int g_cs; static int g_eye; static int g_flags; static VRBounds g_b; static int g_hasB;
static void Nop(void* s) { (void)s; }
static int g_linear; /* like xrizer: its Vulkan backend panics (todo!) on ColorSpace_Linear */
static int FakeSubmit(void* self, int eye, const VRTexture* t, const VRBounds* b, int flags)
{ (void)self; g_calls++; if (t->eColorSpace == 2) g_linear++; g_eye = eye; g_handle = t->handle; g_cs = t->eColorSpace; g_flags = flags; g_hasB = b != 0; if (b) g_b = *b; return 0; }
static void* g_vt[8] = { (void*)Nop, (void*)Nop, (void*)Nop, (void*)Nop, (void*)Nop, (void*)FakeSubmit, (void*)Nop, (void*)Nop };
static struct { void** vt; } g_obj = { g_vt };
__declspec(dllexport) void* VR_GetGenericInterface(const char* v, int* err)
{ const char* w = "IVRCompositor_026"; int i = 0; for (; w[i] && v[i] == w[i]; i++) ; if (w[i] || v[i]) { *err = 105; return 0; } *err = 0; return &g_obj; }
__declspec(dllexport) int Fake_LinearSubmits(void) { return g_linear; }
__declspec(dllexport) void Fake_Last(void** handle, int* cs, int* calls, int* eye, float* bounds)
{ *handle = g_handle; *cs = g_cs; *calls = g_calls; *eye = g_eye; bounds[0] = g_b.uMin; bounds[1] = g_b.vMin; bounds[2] = g_b.uMax; bounds[3] = g_b.vMax; }
