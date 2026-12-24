// is compiled here with d3dcompiler_47 and drawn directly on Unity's render thread through
// into the camera target that is bound when the event fires (KSP's galaxy camera).
// Threading: everything that touches the immediate context runs on the render thread (event callback). The main
// thread only creates device objects (thread-safe in D3D11) and fills frame command lists, published under a lock.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <vector>
#include <string>

#define EXPORT extern "C" __declspec(dllexport)

typedef HRESULT (WINAPI *PFN_D3DCompile)(LPCVOID, SIZE_T, LPCSTR, const D3D_SHADER_MACRO*, ID3DInclude*, LPCSTR, LPCSTR, UINT, UINT, ID3DBlob**, ID3DBlob**);

static ID3D11Device* g_dev = nullptr;
static PFN_D3DCompile g_compile = nullptr;
typedef HRESULT (WINAPI *PFN_D3DCreateBlob)(SIZE_T, ID3DBlob**);
static PFN_D3DCreateBlob g_blob = nullptr;
static std::string g_cache; static bool g_useCache = true; static int g_fromCache = 0;    // compiled programs are kept on disk: the planets' takes seconds
static char g_err[8192] = "";
static SRWLOCK g_lock = SRWLOCK_INIT;
static FILE* g_log = nullptr;

static void Log(const char* fmt, ...)
{
    if (!g_log) return;
    va_list a; va_start(a, fmt); vfprintf(g_log, fmt, a); va_end(a); fputc('\n', g_log); fflush(g_log);
}
static void SetErr(const char* fmt, ...)
{
    va_list a; va_start(a, fmt); char was[256]; memcpy(was, g_err, 255); was[255] = 0; vsnprintf(g_err, sizeof(g_err), fmt, a); va_end(a);
    static int said = 0; if (strncmp(was, g_err, 255) || said < 3) { if (strncmp(was, g_err, 255)) said = 0; if (++said <= 3) Log("ERROR %s", g_err); }   // a fault that comes back every frame must not fill the disk
}

// ------------------------------------------------------------------ resources
struct Program
{
    ID3D11VertexShader* vs = nullptr; ID3D11GeometryShader* gs = nullptr; ID3D11PixelShader* ps = nullptr;
    ID3D11InputLayout* il = nullptr; UINT stride = 0;
};
struct VB
{
    ID3D11Buffer* buf = nullptr; UINT stride = 0, cap = 0, count = 0, room = 0;      // room: vertices the GPU buffer holds now; it grows to what is used, never beyond cap
    // main thread writes 'main'; KCR_EndFrame publishes it as 'ready' together with that frame's draw list, so a
    // frame never draws new vertices with old constants (or the reverse) when the render thread lags a frame
    std::vector<unsigned char> mainData, readyData; bool mainDirty = false, readyDirty = false; UINT mainCount = 0, readyCount = 0;
};
struct Tex
{
    ID3D11Texture2D* tex = nullptr; ID3D11ShaderResourceView* srv = nullptr;
    ID3D11RenderTargetView* face[6] = {}; UINT size = 0;                 // cube render targets (KCR_CreateCubeTarget)
};
struct IB
{
    ID3D11Buffer* buf = nullptr; UINT cap = 0, count = 0;
    std::vector<unsigned> mainData, readyData; bool mainDirty = false, readyDirty = false; UINT mainCount = 0, readyCount = 0;
};
static std::vector<IB*> g_ibs;

static std::vector<Program> g_progs;
static std::vector<VB*> g_vbs;
static std::vector<Tex> g_texs;
static std::vector<int> g_pendingMip; static std::vector<std::vector<unsigned char>> g_pendingMipData; static std::vector<int> g_pendingMipPitch;

enum { BLEND_OPAQUE = 0, BLEND_ADD = 1, BLEND_PREMUL = 2, BLEND_SE_MODEL = 3, BLEND_SCREEN = 4, BLEND_MUL = 5, BLEND_COUNT = 6 };
static ID3D11BlendState* g_blend[BLEND_COUNT] = {};
static ID3D11RasterizerState* g_rs = nullptr;
static ID3D11DepthStencilState* g_ds = nullptr;
static ID3D11SamplerState* g_samp[2] = {};          // 0 linear clamp, 1 linear wrap
static ID3D11Buffer* g_cb = nullptr;               // 4 KB dynamic constant buffer (b0, per draw)
static ID3D11Buffer* g_sysCB = nullptr;            // b1: render-thread facts about the bound target (SysCB in the HLSL)
struct SysCB { float flipY, srgb, width, height; float vpX, vpY, frame, pad; };
static const UINT CB_BYTES = 4096;

// ------------------------------------------------------------------ frame command lists
struct DrawCmd
{
    int prog, vb, first, count, topo, blend; int tex[4]; int target; // target 0 = HDR layer, 1 = camera target (composite),
                                                                     // 1000 + cubeTex*6 + face = a cube render target face
    int kind = 0, ib = -1; float clear[4] = {0, 0, 0, 0};            // kind 0 draw, 1 indexed draw (triangle list), 2 clear target
    unsigned char cb[CB_BYTES]; UINT cbBytes;
};
struct Frame { std::vector<DrawCmd> cmds; float clear[4] = {0, 0, 0, 0}; bool valid = false; int w = 0, h = 0; };      // w, h: the picture it was made for
// frames are published into a small ring; the plugin event carries the slot it was recorded for
// (CommandBuffer.IssuePluginEventAndData), so a lagging render thread still draws each frame with its own constants
static const int SLOTS = 64;   // KSP renders the sky camera several times per frame (reflection cube faces) and the render thread runs a frame behind
static Frame g_build, g_slots[SLOTS]; static int g_nextSlot = 0, g_lastSlot = -1;

// HDR layer (owned by the render thread)
static ID3D11Texture2D* g_hdr = nullptr; static ID3D11RenderTargetView* g_hdrRTV = nullptr; static ID3D11ShaderResourceView* g_hdrSRV = nullptr;
static UINT g_hdrW = 0, g_hdrH = 0;
static volatile LONG g_flipMode = -1;               // -1 auto (back buffer = upright, render texture = flipped), 0 never, 1 always
static int g_frames = 0;

static bool CreateStates()
{
    D3D11_BLEND_DESC bd = {};
    bd.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
    // opaque
    bd.RenderTarget[0].BlendEnable = FALSE;
    if (FAILED(g_dev->CreateBlendState(&bd, &g_blend[BLEND_OPAQUE]))) return false;
    bd.RenderTarget[0].BlendEnable = TRUE;
    bd.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE; bd.RenderTarget[0].DestBlend = D3D11_BLEND_ONE; bd.RenderTarget[0].BlendOp = D3D11_BLEND_OP_ADD;
    bd.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ONE; bd.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_ONE; bd.RenderTarget[0].BlendOpAlpha = D3D11_BLEND_OP_ADD;
    if (FAILED(g_dev->CreateBlendState(&bd, &g_blend[BLEND_ADD]))) return false;
    // premultiplied alpha
    bd.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE; bd.RenderTarget[0].DestBlend = D3D11_BLEND_INV_SRC_ALPHA;
    bd.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ONE; bd.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA;
    if (FAILED(g_dev->CreateBlendState(&bd, &g_blend[BLEND_PREMUL]))) return false;
    // negative rgb and alpha = absorption: dst = src + dst * (1 - srcAlpha)
    bd.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE; bd.RenderTarget[0].DestBlend = D3D11_BLEND_INV_SRC_ALPHA;
    bd.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ZERO; bd.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_ONE;
    if (FAILED(g_dev->CreateBlendState(&bd, &g_blend[BLEND_SE_MODEL]))) return false;
    // screen: dst = src + dst * (1 - src); tone mapped layer over the already tone mapped sky, alpha kept
    bd.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE; bd.RenderTarget[0].DestBlend = D3D11_BLEND_INV_SRC_COLOR;
    bd.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ZERO; bd.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_ONE;
    if (FAILED(g_dev->CreateBlendState(&bd, &g_blend[BLEND_SCREEN]))) return false;
    // times what is there
    bd.RenderTarget[0].SrcBlend = D3D11_BLEND_ZERO; bd.RenderTarget[0].DestBlend = D3D11_BLEND_SRC_COLOR;
    bd.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ZERO; bd.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_SRC_ALPHA;
    if (FAILED(g_dev->CreateBlendState(&bd, &g_blend[BLEND_MUL]))) return false;

    D3D11_RASTERIZER_DESC rd = {}; rd.FillMode = D3D11_FILL_SOLID; rd.CullMode = D3D11_CULL_NONE; rd.DepthClipEnable = FALSE;
    if (FAILED(g_dev->CreateRasterizerState(&rd, &g_rs))) return false;
    D3D11_DEPTH_STENCIL_DESC dd = {}; dd.DepthEnable = FALSE; dd.StencilEnable = FALSE;
    if (FAILED(g_dev->CreateDepthStencilState(&dd, &g_ds))) return false;
    D3D11_SAMPLER_DESC sd = {}; sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR; sd.MaxLOD = D3D11_FLOAT32_MAX; sd.MaxAnisotropy = 1;
    sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    if (FAILED(g_dev->CreateSamplerState(&sd, &g_samp[0]))) return false;
    sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_WRAP;
    if (FAILED(g_dev->CreateSamplerState(&sd, &g_samp[1]))) return false;
    D3D11_BUFFER_DESC cbd = {}; cbd.ByteWidth = CB_BYTES; cbd.Usage = D3D11_USAGE_DYNAMIC; cbd.BindFlags = D3D11_BIND_CONSTANT_BUFFER; cbd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    if (FAILED(g_dev->CreateBuffer(&cbd, nullptr, &g_cb))) return false;
    cbd.ByteWidth = sizeof(SysCB);
    if (FAILED(g_dev->CreateBuffer(&cbd, nullptr, &g_sysCB))) return false;
    return true;
}

EXPORT int KCR_Init(void* anyResource, const char* logPath)
{
    if (logPath && !g_log) g_log = fopen(logPath, "w");
    if (g_dev) return 1;
    if (!anyResource) { SetErr("KCR_Init: null resource"); return 0; }
    ID3D11Resource* r = (ID3D11Resource*)anyResource;
    r->GetDevice(&g_dev);
    if (!g_dev) { SetErr("KCR_Init: GetDevice failed"); return 0; }
    HMODULE h = LoadLibraryA("d3dcompiler_47.dll");
    if (!h) h = LoadLibraryA("d3dcompiler_46.dll");
    if (!h) { SetErr("KCR_Init: d3dcompiler_47.dll not found"); return 0; }
    g_compile = (PFN_D3DCompile)GetProcAddress(h, "D3DCompile");
    if (!g_compile) { SetErr("KCR_Init: D3DCompile missing"); return 0; }
    g_blob = (PFN_D3DCreateBlob)GetProcAddress(h, "D3DCreateBlob");
    if (logPath)
    {
        std::string d(logPath); size_t k = d.find_last_of("/\\"); d = k == std::string::npos ? std::string("Cache") : d.substr(0, k + 1) + "Cache";
        CreateDirectoryA(d.c_str(), nullptr); g_cache = d + "\\";
    }
    // the render thread reads these lists while the main thread adds to them: they must never move
    g_progs.reserve(256); g_vbs.reserve(4096); g_ibs.reserve(4096); g_texs.reserve(8192);
    if (!CreateStates()) { SetErr("KCR_Init: state creation failed"); return 0; }
    Log("KCR_Init ok, feature level 0x%x", g_dev->GetFeatureLevel());
    return 1;
}

EXPORT const char* KCR_LastError() { return g_err; }
EXPORT void KCR_SetFlipMode(int mode) { InterlockedExchange(&g_flipMode, mode < -1 ? -1 : (mode > 1 ? 1 : mode)); }

static std::string CacheFile(const char* src, const char* entry, const char* target)
{
    unsigned long long h = 1469598103934665603ull; const char* part[3] = { src, entry, target };
    for (int i = 0; i < 3; i++) for (const char* s = part[i]; *s; s++) { h ^= (unsigned char)*s; h *= 1099511628211ull; }
    char b[40]; snprintf(b, sizeof(b), "sh_%016llx.cso", h); return g_cache + b;
}
static ID3DBlob* Compile(const char* src, const char* entry, const char* target, const char* name)
{
    ID3DBlob* code = nullptr; ID3DBlob* err = nullptr; std::string file;
    if (!g_cache.empty() && g_blob)
    {
        file = CacheFile(src, entry, target); FILE* f = g_useCache ? fopen(file.c_str(), "rb") : nullptr;
        if (f)
        {
            std::vector<unsigned char> d; unsigned char b[65536]; size_t n; while ((n = fread(b, 1, sizeof(b), f)) > 0) d.insert(d.end(), b, b + n); fclose(f);
            if (d.size() > 32 && !memcmp(d.data(), "DXBC", 4) && *(UINT*)(d.data() + 24) == d.size() && SUCCEEDED(g_blob(d.size(), &code)))
            { memcpy(code->GetBufferPointer(), d.data(), d.size()); g_fromCache++; return code; }
        }
    }
    HRESULT hr = g_compile(src, strlen(src), name, nullptr, nullptr, entry, target, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &err);
    if (FAILED(hr))
    {
        SetErr("%s %s: %s", name, entry, err ? (const char*)err->GetBufferPointer() : "unknown error");
        if (err) err->Release(); if (code) code->Release();
        return nullptr;
    }
    if (err) err->Release();
    if (!file.empty())
    {
        std::string tmp = file + ".tmp"; FILE* f = fopen(tmp.c_str(), "wb");
        if (f) { size_t n = fwrite(code->GetBufferPointer(), 1, code->GetBufferSize(), f); fclose(f); if (n == code->GetBufferSize()) MoveFileExA(tmp.c_str(), file.c_str(), MOVEFILE_REPLACE_EXISTING); else DeleteFileA(tmp.c_str()); }
    }
    return code;
}

// layout: comma separated attributes bound to TEXCOORD0..N: 1..4 = that many floats, 'c' = 4 x UNORM8 colour, 'h' = 4 x half
// An empty layout means no vertex buffer (vertex id driven, e.g. fullscreen triangle).
static int CreateProgram(const char* name, const char* src, const char* layout, int useGS);
EXPORT int KCR_CreateProgram(const char* name, const char* src, const char* layout, int useGS)
{
    g_fromCache = 0; int id = CreateProgram(name, src, layout, useGS);
    if (id < 0 && g_fromCache > 0) { g_useCache = false; id = CreateProgram(name, src, layout, useGS); g_useCache = true; if (id >= 0) g_err[0] = 0; }     // a damaged file: once more from the source
    return id;
}
static int CreateProgram(const char* name, const char* src, const char* layout, int useGS)
{
    if (!g_dev) { SetErr("not initialised"); return -1; }
    Program p;
    ID3DBlob* vsb = Compile(src, "VS", "vs_5_0", name); if (!vsb) return -1;
    ID3DBlob* psb = Compile(src, "PS", "ps_5_0", name); if (!psb) { vsb->Release(); return -1; }
    ID3DBlob* gsb = nullptr;
    if (useGS) { gsb = Compile(src, "GS", "gs_5_0", name); if (!gsb) { vsb->Release(); psb->Release(); return -1; } }
    HRESULT hr = g_dev->CreateVertexShader(vsb->GetBufferPointer(), vsb->GetBufferSize(), nullptr, &p.vs);
    if (SUCCEEDED(hr)) hr = g_dev->CreatePixelShader(psb->GetBufferPointer(), psb->GetBufferSize(), nullptr, &p.ps);
    if (SUCCEEDED(hr) && gsb) hr = g_dev->CreateGeometryShader(gsb->GetBufferPointer(), gsb->GetBufferSize(), nullptr, &p.gs);
    if (SUCCEEDED(hr) && layout && *layout)
    {
        std::vector<D3D11_INPUT_ELEMENT_DESC> el; UINT off = 0; int idx = 0;
        const char* s = layout;
        while (*s)
        {
            DXGI_FORMAT f; UINT bytes;
            if (*s == 'c' || *s == 'C') { f = DXGI_FORMAT_R8G8B8A8_UNORM; bytes = 4; }
            else if (*s == 'h' || *s == 'H') { f = DXGI_FORMAT_R16G16B16A16_FLOAT; bytes = 8; }
            else
            {
                int n = atoi(s); if (n < 1) n = 1; if (n > 4) n = 4;
                f = n == 1 ? DXGI_FORMAT_R32_FLOAT : n == 2 ? DXGI_FORMAT_R32G32_FLOAT : n == 3 ? DXGI_FORMAT_R32G32B32_FLOAT : DXGI_FORMAT_R32G32B32A32_FLOAT;
                bytes = 4 * n;
            }
            D3D11_INPUT_ELEMENT_DESC d = { "TEXCOORD", (UINT)idx, f, 0, off, D3D11_INPUT_PER_VERTEX_DATA, 0 };
            el.push_back(d); off += bytes; idx++;
            while (*s && *s != ',') s++; if (*s == ',') s++;
        }
        p.stride = off;
        hr = g_dev->CreateInputLayout(el.data(), (UINT)el.size(), vsb->GetBufferPointer(), vsb->GetBufferSize(), &p.il);
    }
    vsb->Release(); psb->Release(); if (gsb) gsb->Release();
    if (FAILED(hr)) { SetErr("%s: shader/layout creation failed 0x%08x", name, (unsigned)hr); return -1; }
    if (g_progs.size() >= g_progs.capacity()) { SetErr("too many programs"); return -1; }
    AcquireSRWLockExclusive(&g_lock);
    g_progs.push_back(p); int id = (int)g_progs.size() - 1;
    ReleaseSRWLockExclusive(&g_lock);
    Log("program %d '%s' stride %u gs %d", id, name, p.stride, useGS);
    return id;
}

static bool GrowVB(VB* v, UINT need)
{
    if (v->buf && v->room >= need) return true; UINT n = need + need / 2; if (n > v->cap) n = v->cap; if (n < need) return false;
    D3D11_BUFFER_DESC bd = {}; bd.ByteWidth = v->stride * n; bd.Usage = D3D11_USAGE_DYNAMIC; bd.BindFlags = D3D11_BIND_VERTEX_BUFFER; bd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE; ID3D11Buffer* b = nullptr;
    if (FAILED(g_dev->CreateBuffer(&bd, nullptr, &b))) return false; if (v->buf) v->buf->Release(); v->buf = b; v->room = n; return true;
}
EXPORT int KCR_CreateVB(int stride, int maxVerts)
{
    if (!g_dev || g_vbs.size() >= g_vbs.capacity()) return -1;
    VB* v = new VB(); v->stride = stride; v->cap = maxVerts;
    // the lists of far galaxies may hold millions and mostly hold thousands: made at full size they took over a gigabyte
    if (!GrowVB(v, (UINT)(maxVerts < 4096 ? maxVerts : 4096))) { SetErr("CreateVB failed (%d x %d)", stride, maxVerts); delete v; return -1; }
    AcquireSRWLockExclusive(&g_lock); g_vbs.push_back(v); int id = (int)g_vbs.size() - 1; ReleaseSRWLockExclusive(&g_lock);
    return id;
}

// main thread: new contents for the frame being built; published by KCR_EndFrame, uploaded by the render thread
EXPORT void KCR_UploadVB(int id, const void* data, int vertCount)
{
    if (id < 0 || id >= (int)g_vbs.size() || vertCount < 0) return;
    VB* v = g_vbs[id]; if ((UINT)vertCount > v->cap) vertCount = (int)v->cap;
    v->mainData.resize((size_t)vertCount * v->stride); if (vertCount) memcpy(v->mainData.data(), data, (size_t)vertCount * v->stride);
    v->mainCount = (UINT)vertCount; v->mainDirty = true;
}

// format 0 = RGBA8 (unorm), 1 = R8, 2 = RGBA16F, 3 = R32F; mip chain generated for RGBA8 when mips != 0
EXPORT int KCR_CreateTexture2D(int w, int h, int format, const void* data, int rowPitch, int mips)
{
    if (!g_dev || g_texs.size() >= g_texs.capacity()) return -1;
    DXGI_FORMAT f = format == 0 ? DXGI_FORMAT_R8G8B8A8_UNORM : format == 1 ? DXGI_FORMAT_R8_UNORM : format == 2 ? DXGI_FORMAT_R16G16B16A16_FLOAT : DXGI_FORMAT_R32_FLOAT;
    Tex t;
    D3D11_TEXTURE2D_DESC td = {}; td.Width = w; td.Height = h; td.ArraySize = 1; td.Format = f; td.SampleDesc.Count = 1;
    td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    bool genMips = mips && (format == 0 || format == 1);
    if (genMips) { td.MipLevels = 0; td.BindFlags |= D3D11_BIND_RENDER_TARGET; td.MiscFlags = D3D11_RESOURCE_MISC_GENERATE_MIPS; td.Usage = D3D11_USAGE_DEFAULT; }
    else { td.MipLevels = 1; td.Usage = D3D11_USAGE_IMMUTABLE; }
    D3D11_SUBRESOURCE_DATA sd = { data, (UINT)rowPitch, 0 };
    HRESULT hr = g_dev->CreateTexture2D(&td, genMips ? nullptr : &sd, &t.tex);
    if (SUCCEEDED(hr)) hr = g_dev->CreateShaderResourceView(t.tex, nullptr, &t.srv);
    if (FAILED(hr)) { SetErr("CreateTexture2D %dx%d fmt %d failed 0x%08x", w, h, format, (unsigned)hr); return -1; }
    AcquireSRWLockExclusive(&g_lock);
    g_texs.push_back(t); int id = (int)g_texs.size() - 1;
    if (genMips) { g_pendingMip.push_back(id); g_pendingMipData.push_back(std::vector<unsigned char>((const unsigned char*)data, (const unsigned char*)data + (size_t)rowPitch * h)); g_pendingMipPitch.push_back(rowPitch); }
    ReleaseSRWLockExclusive(&g_lock);
    return id;
}

// new contents for a texture made with mips != 0 (RGBA8/R8, same size): uploaded and its mips regenerated on the render
// thread before the next frame draws (planet preview maps reuse a fixed set of slots instead of leaking new textures)
EXPORT int KCR_UpdateTexture2D(int id, const void* data, int rowPitch, int h)
{
    if (id < 0 || id >= (int)g_texs.size() || !data || rowPitch <= 0 || h <= 0) return 0;
    AcquireSRWLockExclusive(&g_lock);
    for (size_t i = 0; i < g_pendingMip.size(); i++) if (g_pendingMip[i] == id)                     // nothing drawn since the last one: it takes its place, so nothing piles up
    { g_pendingMipData[i].assign((const unsigned char*)data, (const unsigned char*)data + (size_t)rowPitch * h); g_pendingMipPitch[i] = rowPitch; ReleaseSRWLockExclusive(&g_lock); return 1; }
    g_pendingMip.push_back(id); g_pendingMipData.push_back(std::vector<unsigned char>((const unsigned char*)data, (const unsigned char*)data + (size_t)rowPitch * h)); g_pendingMipPitch.push_back(rowPitch);
    ReleaseSRWLockExclusive(&g_lock);
    return 1;
}

// ------------------------------------------------------------------ frame building (main thread)
EXPORT void KCR_BeginFrame(float r, float g, float b, float a)
{
    g_build.cmds.clear(); g_build.clear[0] = r; g_build.clear[1] = g; g_build.clear[2] = b; g_build.clear[3] = a;
}

EXPORT void KCR_ExpectSize(int w, int h) { g_build.w = w; g_build.h = h; }

// topology: 0 point list, 1 triangle list, 2 triangle strip. target: 0 HDR layer, 1 composite into the camera target
EXPORT void KCR_Draw(int prog, int vb, int first, int count, int topo, int blend, const void* cb, int cbBytes,
                     int tex0, int tex1, int tex2, int tex3, int target)
{
    DrawCmd c; c.prog = prog; c.vb = vb; c.first = first; c.count = count; c.topo = topo; c.blend = blend;
    c.tex[0] = tex0; c.tex[1] = tex1; c.tex[2] = tex2; c.tex[3] = tex3; c.target = target;
    c.cbBytes = cbBytes < 0 ? 0 : (cbBytes > (int)CB_BYTES ? CB_BYTES : (UINT)cbBytes);
    if (cb && c.cbBytes) memcpy(c.cb, cb, c.cbBytes);
    g_build.cmds.push_back(c);
}

// triangle list draw through an index buffer (KCR_CreateIB/KCR_UploadIB); count < 0 = all uploaded indices
EXPORT void KCR_DrawIndexed(int prog, int vb, int ib, int firstIndex, int indexCount, int blend, const void* cb, int cbBytes,
                            int tex0, int tex1, int tex2, int tex3, int target)
{
    DrawCmd c; c.kind = 1; c.prog = prog; c.vb = vb; c.ib = ib; c.first = firstIndex; c.count = indexCount; c.topo = 1; c.blend = blend;
    c.tex[0] = tex0; c.tex[1] = tex1; c.tex[2] = tex2; c.tex[3] = tex3; c.target = target;
    c.cbBytes = cbBytes < 0 ? 0 : (cbBytes > (int)CB_BYTES ? CB_BYTES : (UINT)cbBytes);
    if (cb && c.cbBytes) memcpy(c.cb, cb, c.cbBytes);
    g_build.cmds.push_back(c);
}

EXPORT void KCR_ClearTarget(int target, float r, float g, float b, float a)
{
    DrawCmd c; c.kind = 2; c.prog = -1; c.vb = -1; c.first = 0; c.count = 0; c.topo = 0; c.blend = 0;
    c.tex[0] = c.tex[1] = c.tex[2] = c.tex[3] = -1; c.target = target; c.cbBytes = 0;
    c.clear[0] = r; c.clear[1] = g; c.clear[2] = b; c.clear[3] = a;
    g_build.cmds.push_back(c);
}

EXPORT int KCR_CreateIB(int maxIndices)
{
    if (!g_dev || maxIndices <= 0 || g_ibs.size() >= g_ibs.capacity()) return -1;
    IB* b = new IB(); b->cap = (UINT)maxIndices;
    D3D11_BUFFER_DESC bd = {}; bd.ByteWidth = (UINT)(4 * maxIndices); bd.Usage = D3D11_USAGE_DYNAMIC; bd.BindFlags = D3D11_BIND_INDEX_BUFFER; bd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    if (FAILED(g_dev->CreateBuffer(&bd, nullptr, &b->buf))) { SetErr("CreateIB failed (%d)", maxIndices); delete b; return -1; }
    b->mainData.resize(maxIndices); b->readyData.resize(maxIndices);
    AcquireSRWLockExclusive(&g_lock); g_ibs.push_back(b); int id = (int)g_ibs.size() - 1; ReleaseSRWLockExclusive(&g_lock);
    return id;
}

EXPORT void KCR_UploadIB(int id, const unsigned* data, int count)
{
    if (id < 0 || id >= (int)g_ibs.size() || count < 0) return;
    IB* b = g_ibs[id]; if ((UINT)count > b->cap) count = (int)b->cap;
    memcpy(b->mainData.data(), data, (size_t)count * 4);
    b->mainCount = (UINT)count; b->mainDirty = true;
}

// RGBA16F cube map usable both as 6 render targets (target 1000 + id*6 + face) and as a TextureCube shader input (id)
EXPORT int KCR_CreateCubeTarget(int size)
{
    if (!g_dev || size <= 0 || g_texs.size() >= g_texs.capacity()) return -1;
    Tex t; t.size = (UINT)size;
    D3D11_TEXTURE2D_DESC td = {}; td.Width = size; td.Height = size; td.MipLevels = 1; td.ArraySize = 6; td.Format = DXGI_FORMAT_R16G16B16A16_FLOAT;
    td.SampleDesc.Count = 1; td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE; td.MiscFlags = D3D11_RESOURCE_MISC_TEXTURECUBE;
    HRESULT hr = g_dev->CreateTexture2D(&td, nullptr, &t.tex);
    if (SUCCEEDED(hr)) hr = g_dev->CreateShaderResourceView(t.tex, nullptr, &t.srv);
    for (int f = 0; f < 6 && SUCCEEDED(hr); f++)
    {
        D3D11_RENDER_TARGET_VIEW_DESC rd = {}; rd.Format = td.Format; rd.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2DARRAY;
        rd.Texture2DArray.MipSlice = 0; rd.Texture2DArray.FirstArraySlice = f; rd.Texture2DArray.ArraySize = 1;
        hr = g_dev->CreateRenderTargetView(t.tex, &rd, &t.face[f]);
    }
    if (FAILED(hr)) { SetErr("CreateCubeTarget %d failed 0x%08x", size, (unsigned)hr); return -1; }
    AcquireSRWLockExclusive(&g_lock); g_texs.push_back(t); int id = (int)g_texs.size() - 1; ReleaseSRWLockExclusive(&g_lock);
    Log("cube target %d: %dx%d x6 RGBA16F", id, size, size);
    return id;
}

// returns the slot to pass as the event data (IssuePluginEventAndData); the plain event draws the latest slot
EXPORT int KCR_EndFrame()
{
    AcquireSRWLockExclusive(&g_lock);
    int slot = g_nextSlot; g_nextSlot = (g_nextSlot + 1) % SLOTS;
    Frame& f = g_slots[slot];
    f.cmds.swap(g_build.cmds); memcpy(f.clear, g_build.clear, sizeof(f.clear)); f.valid = true; f.w = g_build.w; f.h = g_build.h; g_lastSlot = slot;
    for (VB* v : g_vbs)
        if (v->mainDirty) { v->mainData.swap(v->readyData); v->readyCount = v->mainCount; v->readyDirty = true; v->mainDirty = false; }
    for (IB* b : g_ibs)
        if (b->mainDirty) { b->mainData.swap(b->readyData); b->readyCount = b->mainCount; b->readyDirty = true; b->mainDirty = false; }
    ReleaseSRWLockExclusive(&g_lock);
    return slot;
}

// ------------------------------------------------------------------ render thread
struct SavedState
{
    ID3D11RenderTargetView* rtv[8] = {}; ID3D11DepthStencilView* dsv = nullptr;
    D3D11_VIEWPORT vp[16]; UINT nvp = 16;
    ID3D11RasterizerState* rs = nullptr; ID3D11BlendState* bs = nullptr; FLOAT bf[4]; UINT sm = 0;
    ID3D11DepthStencilState* ds = nullptr; UINT sref = 0;
    ID3D11InputLayout* il = nullptr; D3D11_PRIMITIVE_TOPOLOGY topo;
    ID3D11Buffer* vb = nullptr; UINT vbStride = 0, vbOff = 0;
    ID3D11Buffer* ib = nullptr; DXGI_FORMAT ibFmt; UINT ibOff = 0;
    ID3D11VertexShader* vs = nullptr; ID3D11GeometryShader* gs = nullptr; ID3D11PixelShader* ps = nullptr;
    ID3D11HullShader* hs = nullptr; ID3D11DomainShader* ds_ = nullptr;
    ID3D11Buffer* vcb[2] = {}; ID3D11Buffer* gcb[2] = {}; ID3D11Buffer* pcb[2] = {};
    ID3D11ShaderResourceView* srv[8] = {}; ID3D11ShaderResourceView* gsrv = nullptr; ID3D11ShaderResourceView* vsrv = nullptr;
    ID3D11SamplerState* samp[2] = {};
};
static void Save(ID3D11DeviceContext* c, SavedState& s)
{
    c->OMGetRenderTargets(8, s.rtv, &s.dsv);
    c->RSGetViewports(&s.nvp, s.vp);
    c->RSGetState(&s.rs); c->OMGetBlendState(&s.bs, s.bf, &s.sm); c->OMGetDepthStencilState(&s.ds, &s.sref);
    c->IAGetInputLayout(&s.il); c->IAGetPrimitiveTopology(&s.topo);
    c->IAGetVertexBuffers(0, 1, &s.vb, &s.vbStride, &s.vbOff); c->IAGetIndexBuffer(&s.ib, &s.ibFmt, &s.ibOff);
    c->VSGetShader(&s.vs, nullptr, nullptr); c->GSGetShader(&s.gs, nullptr, nullptr); c->PSGetShader(&s.ps, nullptr, nullptr);
    c->HSGetShader(&s.hs, nullptr, nullptr); c->DSGetShader(&s.ds_, nullptr, nullptr);
    c->VSGetConstantBuffers(0, 2, s.vcb); c->GSGetConstantBuffers(0, 2, s.gcb); c->PSGetConstantBuffers(0, 2, s.pcb);
    c->PSGetShaderResources(0, 8, s.srv); c->GSGetShaderResources(0, 1, &s.gsrv); c->VSGetShaderResources(0, 1, &s.vsrv);
    c->PSGetSamplers(0, 2, s.samp);
}
template <class T> static void Rel(T*& p) { if (p) { p->Release(); p = nullptr; } }
static void Restore(ID3D11DeviceContext* c, SavedState& s)
{
    c->OMSetRenderTargets(8, s.rtv, s.dsv);
    c->RSSetViewports(s.nvp, s.vp);
    c->RSSetState(s.rs); c->OMSetBlendState(s.bs, s.bf, s.sm); c->OMSetDepthStencilState(s.ds, s.sref);
    c->IASetInputLayout(s.il); c->IASetPrimitiveTopology(s.topo);
    c->IASetVertexBuffers(0, 1, &s.vb, &s.vbStride, &s.vbOff); c->IASetIndexBuffer(s.ib, s.ibFmt, s.ibOff);
    c->VSSetShader(s.vs, nullptr, 0); c->GSSetShader(s.gs, nullptr, 0); c->PSSetShader(s.ps, nullptr, 0);
    c->HSSetShader(s.hs, nullptr, 0); c->DSSetShader(s.ds_, nullptr, 0);
    c->VSSetConstantBuffers(0, 2, s.vcb); c->GSSetConstantBuffers(0, 2, s.gcb); c->PSSetConstantBuffers(0, 2, s.pcb);
    c->PSSetShaderResources(0, 8, s.srv); c->GSSetShaderResources(0, 1, &s.gsrv); c->VSSetShaderResources(0, 1, &s.vsrv);
    c->PSSetSamplers(0, 2, s.samp);
    for (int i = 0; i < 8; i++) Rel(s.rtv[i]);
    Rel(s.dsv); Rel(s.rs); Rel(s.bs); Rel(s.ds); Rel(s.il); Rel(s.vb); Rel(s.ib); Rel(s.vs); Rel(s.gs); Rel(s.ps); Rel(s.hs); Rel(s.ds_);
    for (int i = 0; i < 2; i++) { Rel(s.vcb[i]); Rel(s.gcb[i]); Rel(s.pcb[i]); } for (int i = 0; i < 8; i++) Rel(s.srv[i]); Rel(s.gsrv); Rel(s.vsrv); Rel(s.samp[0]); Rel(s.samp[1]);
}

struct RT { ID3D11Texture2D* t = nullptr; ID3D11RenderTargetView* rtv = nullptr; ID3D11ShaderResourceView* srv = nullptr; UINT w = 0, h = 0; };
static const int BLOOM_LEVELS = 6;
struct BloomSet { UINT w = 0, h = 0; RT D[BLOOM_LEVELS + 1], T[BLOOM_LEVELS + 1], B[BLOOM_LEVELS + 1], S; };
static BloomSet g_bloomCache[3]; static int g_bloomNext = 0;
static ID3D11ShaderResourceView* g_bloomSRV = nullptr;
static int g_bp[5] = { -1, -1, -1, -1, -1 };   // down-first, down, blur H, blur V, sum
static void FreeRT(RT& r) { if (r.rtv) r.rtv->Release(); if (r.srv) r.srv->Release(); if (r.t) r.t->Release(); r = RT(); }
static bool MakeRT(RT& r, UINT w, UINT h)
{
    D3D11_TEXTURE2D_DESC td = {}; td.Width = w; td.Height = h; td.MipLevels = 1; td.ArraySize = 1; td.Format = DXGI_FORMAT_R16G16B16A16_FLOAT;
    td.SampleDesc.Count = 1; td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    if (FAILED(g_dev->CreateTexture2D(&td, nullptr, &r.t))) return false;
    g_dev->CreateRenderTargetView(r.t, nullptr, &r.rtv); g_dev->CreateShaderResourceView(r.t, nullptr, &r.srv);
    r.w = w; r.h = h; return r.rtv && r.srv;
}
static BloomSet* EnsureBloom(UINT w, UINT h)
{
    for (int i = 0; i < 3; i++) if (g_bloomCache[i].w == w && g_bloomCache[i].h == h && g_bloomCache[i].S.srv) return &g_bloomCache[i];
    BloomSet& b = g_bloomCache[g_bloomNext]; g_bloomNext = (g_bloomNext + 1) % 3;
    for (int k = 0; k <= BLOOM_LEVELS; k++) { FreeRT(b.D[k]); FreeRT(b.T[k]); FreeRT(b.B[k]); }
    FreeRT(b.S); b.w = b.h = 0;
    bool ok = true;
    for (int k = 1; k <= BLOOM_LEVELS && ok; k++)
    {
        UINT lw = w >> k, lh = h >> k; if (lw < 1) lw = 1; if (lh < 1) lh = 1;
        ok = MakeRT(b.D[k], lw, lh) && MakeRT(b.T[k], lw, lh) && MakeRT(b.B[k], lw, lh);
    }
    if (ok) ok = MakeRT(b.S, b.D[1].w, b.D[1].h);
    if (!ok) { SetErr("bloom targets %ux%u failed", w, h); return nullptr; }
    b.w = w; b.h = h; Log("bloom chain %ux%u (%d levels)", w, h, BLOOM_LEVELS);
    return &b;
}
EXPORT void KCR_SetBloomPrograms(int first, int down, int blurH, int blurV, int sum)
{
    g_bp[0] = first; g_bp[1] = down; g_bp[2] = blurH; g_bp[3] = blurV; g_bp[4] = sum;
}
// queue the bloom generation from the HDR layer as it stands at this point of the frame. params: threshold, bloom luma limit
EXPORT void KCR_Bloom(float threshold, float limitLuma)
{
    DrawCmd c; c.kind = 3; c.prog = -1; c.vb = -1; c.first = 0; c.count = 0; c.topo = 0; c.blend = 0;
    c.tex[0] = c.tex[1] = c.tex[2] = c.tex[3] = -1; c.target = -1;
    float p[4] = { threshold, limitLuma, 65000.0f, 0.0f }; memcpy(c.cb, p, sizeof(p)); c.cbBytes = sizeof(p);
    g_build.cmds.push_back(c);
}

static bool EnsureHDR(UINT w, UINT h)
{
    // small cache keyed by size: KSP also renders the galaxy camera into a 2048 cube (reflections) between screen frames
    struct Layer { ID3D11Texture2D* t; ID3D11RenderTargetView* rtv; ID3D11ShaderResourceView* srv; UINT w, h; };
    static Layer cache[3] = {}; static int next = 0;
    for (int i = 0; i < 3; i++)
        if (cache[i].t && cache[i].w == w && cache[i].h == h) { g_hdr = cache[i].t; g_hdrRTV = cache[i].rtv; g_hdrSRV = cache[i].srv; g_hdrW = w; g_hdrH = h; return true; }
    Layer& L = cache[next]; next = (next + 1) % 3;
    Rel(L.rtv); Rel(L.srv); Rel(L.t);
    D3D11_TEXTURE2D_DESC td = {}; td.Width = w; td.Height = h; td.MipLevels = 1; td.ArraySize = 1; td.Format = DXGI_FORMAT_R16G16B16A16_FLOAT;
    td.SampleDesc.Count = 1; td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    if (FAILED(g_dev->CreateTexture2D(&td, nullptr, &L.t))) { SetErr("HDR target %ux%u failed", w, h); return false; }
    g_dev->CreateRenderTargetView(L.t, nullptr, &L.rtv); g_dev->CreateShaderResourceView(L.t, nullptr, &L.srv);
    L.w = w; L.h = h; g_hdr = L.t; g_hdrRTV = L.rtv; g_hdrSRV = L.srv; g_hdrW = w; g_hdrH = h; Log("HDR layer %ux%u", w, h);
    return g_hdrRTV && g_hdrSRV;
}

static void FullPass(ID3D11DeviceContext* c, int prog, ID3D11ShaderResourceView* const* srvs, int nsrv, RT& dst, const float* cb16)
{
    if (prog < 0 || prog >= (int)g_progs.size()) return;
    const Program& p = g_progs[prog];
    ID3D11ShaderResourceView* nul[8] = {};
    c->PSSetShaderResources(0, 8, nul);
    c->OMSetRenderTargets(1, &dst.rtv, nullptr);
    D3D11_VIEWPORT v = { 0, 0, (float)dst.w, (float)dst.h, 0, 1 }; c->RSSetViewports(1, &v);
    D3D11_MAPPED_SUBRESOURCE m;
    if (SUCCEEDED(c->Map(g_cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, cb16, 64); c->Unmap(g_cb, 0); }
    c->VSSetShader(p.vs, nullptr, 0); c->GSSetShader(nullptr, nullptr, 0); c->PSSetShader(p.ps, nullptr, 0);
    ID3D11Buffer* cbs[2] = { g_cb, g_sysCB };
    c->VSSetConstantBuffers(0, 2, cbs); c->PSSetConstantBuffers(0, 2, cbs);
    c->PSSetShaderResources(0, nsrv, srvs);
    FLOAT bf[4] = { 0, 0, 0, 0 }; c->OMSetBlendState(g_blend[0], bf, 0xffffffff);
    c->IASetInputLayout(nullptr); ID3D11Buffer* nb = nullptr; UINT z = 0; c->IASetVertexBuffers(0, 1, &nb, &z, &z);
    c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    c->Draw(3, 0);
    c->PSSetShaderResources(0, 8, nul);
}
// bloom: limited downscale of the HDR layer, a chain of halved copies, a Gauss blur of each, and their weighted sum
static void RunBloom(ID3D11DeviceContext* c, const unsigned char* cbBytes)
{
    g_bloomSRV = nullptr;
    for (int i = 0; i < 5; i++) if (g_bp[i] < 0) return;
    BloomSet* b = EnsureBloom(g_hdrW, g_hdrH); if (!b) return;
    float prm[4]; memcpy(prm, cbBytes, sizeof(prm));
    float cb[16] = {};
    ID3D11ShaderResourceView* src[6];
    // level 1: limited 2x2 downscale of the HDR layer
    cb[0] = 1.0f / g_hdrW; cb[1] = 1.0f / g_hdrH; cb[2] = prm[2]; cb[3] = prm[1];
    src[0] = g_hdrSRV; FullPass(c, g_bp[0], src, 1, b->D[1], cb);
    for (int k = 2; k <= BLOOM_LEVELS; k++)
    {
        cb[0] = 1.0f / b->D[k - 1].w; cb[1] = 1.0f / b->D[k - 1].h;
        src[0] = b->D[k - 1].srv; FullPass(c, g_bp[1], src, 1, b->D[k], cb);
    }
    for (int k = 1; k <= BLOOM_LEVELS; k++)
    {
        cb[0] = 1.0f / b->D[k].w; cb[1] = 0; cb[2] = prm[0]; cb[3] = 0;
        src[0] = b->D[k].srv; FullPass(c, g_bp[2], src, 1, b->T[k], cb);
        cb[0] = 0; cb[1] = 1.0f / b->D[k].h; cb[2] = 0;
        src[0] = b->T[k].srv; FullPass(c, g_bp[3], src, 1, b->B[k], cb);
    }
    for (int k = 0; k < BLOOM_LEVELS; k++) src[k] = b->B[k + 1].srv;
    FullPass(c, g_bp[4], src, BLOOM_LEVELS, b->S, cb);
    g_bloomSRV = b->S.srv;
}

// ------------------------------------------------------------------ planet maps made on the graphics card
// A program that gives a colour (SV_Target0) and a height (SV_Target1) for every texel draws a map piece by piece, a few thousandths of a
// second each frame, and the finished pictures are read back a part at a time: nobody notices it. One map at a time.
struct Bake
{
    int prog = -1; UINT w = 0, h = 0, x = 0, y = 0, tw = 128, th = 64; float ms = 3; std::vector<unsigned char> cb;
    ID3D11Texture2D *t[2] = {}, *st[2] = {}; ID3D11RenderTargetView* rtv[2] = {}; ID3D11Query *dis = nullptr, *q0 = nullptr, *q1 = nullptr; bool asked = false, copied = false; int wait = 0, part = 0; UINT row = 0; D3D11_MAPPED_SUBRESOURCE m[2] = {};
    std::vector<unsigned char> out[2]; volatile LONG state = 0;            // 0 free, 1 at work, 2 ready to be fetched, -1 failed
};
static Bake g_bake;
static void BakeFree(ID3D11DeviceContext* c)
{
    Bake& b = g_bake; for (int i = 0; i < 2; i++) { if (b.m[i].pData && c) { c->Unmap(b.st[i], 0); b.m[i].pData = nullptr; } Rel(b.rtv[i]); Rel(b.t[i]); Rel(b.st[i]); } Rel(b.dis); Rel(b.q0); Rel(b.q1); b.asked = b.copied = false;
}
/// 1: begun, 0: busy or not possible. ms: time of the graphics card it may take each frame
EXPORT int KCR_BakeStart(int prog, const void* cb, int cbBytes, int w, int h, float ms)
{
    Bake& b = g_bake; if (!g_dev || prog < 0 || b.state != 0 || cbBytes > (int)CB_BYTES) return 0;
    D3D11_TEXTURE2D_DESC td = {}; td.Width = w; td.Height = h; td.MipLevels = 1; td.ArraySize = 1; td.SampleDesc.Count = 1; bool ok = true;
    for (int i = 0; i < 2 && ok; i++)
    {
        td.Format = i ? DXGI_FORMAT_R32_FLOAT : DXGI_FORMAT_R8G8B8A8_UNORM; td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_RENDER_TARGET; td.CPUAccessFlags = 0;
        ok = SUCCEEDED(g_dev->CreateTexture2D(&td, nullptr, &b.t[i])) && SUCCEEDED(g_dev->CreateRenderTargetView(b.t[i], nullptr, &b.rtv[i]));
        td.Usage = D3D11_USAGE_STAGING; td.BindFlags = 0; td.CPUAccessFlags = D3D11_CPU_ACCESS_READ; ok = ok && SUCCEEDED(g_dev->CreateTexture2D(&td, nullptr, &b.st[i]));
    }
    D3D11_QUERY_DESC qd = { D3D11_QUERY_TIMESTAMP_DISJOINT, 0 }; if (ok && FAILED(g_dev->CreateQuery(&qd, &b.dis))) b.dis = nullptr;
    qd.Query = D3D11_QUERY_TIMESTAMP; if (b.dis && (FAILED(g_dev->CreateQuery(&qd, &b.q0)) || FAILED(g_dev->CreateQuery(&qd, &b.q1)))) { Rel(b.dis); Rel(b.q0); Rel(b.q1); }
    if (!ok) { BakeFree(nullptr); SetErr("map of %d x %d: no room", w, h); return 0; }
    b.prog = prog; b.cb.assign((const unsigned char*)cb, (const unsigned char*)cb + cbBytes); b.w = w; b.h = h; b.x = b.y = 0; b.tw = w < 128 ? w : 128; b.th = 64; b.ms = ms; b.wait = b.part = 0; b.row = 0; b.out[0].resize((size_t)w * h * 4); b.out[1].resize((size_t)w * h * 4);
    InterlockedExchange(&b.state, 1); return 1;
}
EXPORT int KCR_BakeState() { return g_bake.state; }
EXPORT int KCR_BakeRow() { return g_bake.part == 0 ? (int)g_bake.y : (int)g_bake.h; }
/// The finished map (rgba bytes, heights as floats), any thread; frees the place for the next one. Also after a failure.
EXPORT int KCR_BakeFetch(void* rgba, void* height)
{
    Bake& b = g_bake; if (b.state != 2 && b.state != -1) return 0; bool ok = b.state == 2; if (ok) { if (rgba) memcpy(rgba, b.out[0].data(), b.out[0].size()); if (height) memcpy(height, b.out[1].data(), b.out[1].size()); }
    std::vector<unsigned char>().swap(b.out[0]); std::vector<unsigned char>().swap(b.out[1]); InterlockedExchange(&b.state, 0); return ok ? 1 : 0;
}
static void RunBake(ID3D11DeviceContext* c)
{
    Bake& b = g_bake; if (b.state != 1) return;
    if (b.part == 0)
    {
        if (b.asked)                                                         // how long did the last piece take? The next is as large as the time allows
        {
            D3D11_QUERY_DATA_TIMESTAMP_DISJOINT d; UINT64 a = 0, e = 0;
            if (c->GetData(b.dis, &d, sizeof(d), 0) != S_OK || c->GetData(b.q0, &a, 8, 0) != S_OK || c->GetData(b.q1, &e, 8, 0) != S_OK) { if (++b.wait < 30) return; b.tw = 128; b.th = 64; }
            else if (!d.Disjoint && d.Frequency > 0)
            {
                double t = 1000.0 * (double)(e - a) / (double)d.Frequency, k = b.ms / (t > 0.01 ? t : 0.01); k = k > 3 ? 3 : k < 0.2 ? 0.2 : k; double px = (double)b.tw * b.th * k; if (px < 1024) px = 1024;
                UINT W = px >= 16.0 * b.w ? b.w : px >= 65536 ? 512 : px >= 16384 ? 256 : 128; if (W > b.w) W = b.w; if (b.x == 0) b.tw = W; b.th = (UINT)(px / b.tw); if (b.th < 8) b.th = 8; if (b.th > 1024) b.th = 1024;
            }
            b.asked = false; b.wait = 0;
        }
        if (b.prog >= (int)g_progs.size()) { BakeFree(c); InterlockedExchange(&b.state, -1); return; }
        // a row of pieces keeps its height until it is full
        static UINT rowH = 0; if (b.x == 0) rowH = b.th; UINT hh = rowH; if (b.y + hh > b.h) hh = b.h - b.y; UINT ww = b.tw; if (b.x + ww > b.w) ww = b.w - b.x;
        if (b.dis) { c->Begin(b.dis); c->End(b.q0); }
        const Program& p = g_progs[b.prog]; D3D11_MAPPED_SUBRESOURCE m; if (SUCCEEDED(c->Map(g_cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, b.cb.data(), b.cb.size()); c->Unmap(g_cb, 0); }
        c->OMSetRenderTargets(2, b.rtv, nullptr); D3D11_VIEWPORT v = { (float)b.x, (float)b.y, (float)ww, (float)hh, 0, 1 }; c->RSSetViewports(1, &v); c->RSSetState(g_rs); c->OMSetDepthStencilState(g_ds, 0); FLOAT bf[4] = { 0, 0, 0, 0 }; c->OMSetBlendState(g_blend[0], bf, 0xffffffff);
        c->HSSetShader(nullptr, nullptr, 0); c->DSSetShader(nullptr, nullptr, 0); c->VSSetShader(p.vs, nullptr, 0); c->GSSetShader(nullptr, nullptr, 0); c->PSSetShader(p.ps, nullptr, 0); ID3D11Buffer* cbs[2] = { g_cb, g_sysCB }; c->VSSetConstantBuffers(0, 2, cbs); c->PSSetConstantBuffers(0, 2, cbs);
        c->IASetInputLayout(nullptr); ID3D11Buffer* nb = nullptr; UINT z = 0; c->IASetVertexBuffers(0, 1, &nb, &z, &z); c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST); c->Draw(3, 0);
        if (b.dis) { c->End(b.q1); c->End(b.dis); b.asked = true; }
        b.x += ww; if (b.x >= b.w) { b.x = 0; b.y += hh; if (b.y >= b.h) { b.part = 1; b.wait = 0; } }
        ID3D11RenderTargetView* none[2] = {}; c->OMSetRenderTargets(2, none, nullptr); return;
    }
    if (b.part == 1)
    {
        if (!b.copied) { for (int i = 0; i < 2; i++) c->CopyResource(b.st[i], b.t[i]); b.copied = true; return; }
        for (int i = 0; i < 2; i++) if (!b.m[i].pData) { D3D11_MAPPED_SUBRESOURCE m; HRESULT hr = c->Map(b.st[i], 0, D3D11_MAP_READ, b.wait < 120 ? D3D11_MAP_FLAG_DO_NOT_WAIT : 0, &m); if (hr == DXGI_ERROR_WAS_STILL_DRAWING) { b.wait++; return; } if (FAILED(hr)) { BakeFree(c); InterlockedExchange(&b.state, -1); return; } b.m[i] = m; }
        b.part = 2;
    }
    UINT rows = (b.ms >= 7 ? 12582912 : 4194304) / (b.w * 8); if (rows < 1) rows = 1; for (; rows > 0 && b.row < b.h; rows--, b.row++) for (int i = 0; i < 2; i++) memcpy(b.out[i].data() + (size_t)b.row * b.w * 4, (unsigned char*)b.m[i].pData + (size_t)b.row * b.m[i].RowPitch, (size_t)b.w * 4);
    if (b.row >= b.h) { BakeFree(c); InterlockedExchange(&b.state, 2); }
}

static void RenderFrame(int slot)
{
    if (!g_dev) return;
    ID3D11DeviceContext* c = nullptr; g_dev->GetImmediateContext(&c); if (!c) return;
    AcquireSRWLockExclusive(&g_lock);
    if (slot < 0 || slot >= SLOTS) slot = g_lastSlot;
    if (slot < 0 || !g_slots[slot].valid) { ReleaseSRWLockExclusive(&g_lock); c->Release(); return; }
    Frame& fr = g_slots[slot];
    // pending uploads
    for (VB* v : g_vbs)
    {
        if (!v->readyDirty) continue;
        D3D11_MAPPED_SUBRESOURCE m; bool ok = GrowVB(v, v->readyCount);
        if (ok && v->readyCount && SUCCEEDED(c->Map(v->buf, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, v->readyData.data(), (size_t)v->readyCount * v->stride); c->Unmap(v->buf, 0); }
        v->count = ok ? v->readyCount : 0; v->readyDirty = false; if (v->readyData.capacity() > (4u << 20)) std::vector<unsigned char>().swap(v->readyData);
    }
    for (IB* b : g_ibs)
    {
        if (!b->readyDirty) continue;
        D3D11_MAPPED_SUBRESOURCE m;
        if (SUCCEEDED(c->Map(b->buf, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, b->readyData.data(), (size_t)b->readyCount * 4); c->Unmap(b->buf, 0); }
        b->count = b->readyCount; b->readyDirty = false;
    }
    for (size_t i = 0; i < g_pendingMip.size(); i++)
    {
        Tex& t = g_texs[g_pendingMip[i]];
        c->UpdateSubresource(t.tex, 0, nullptr, g_pendingMipData[i].data(), (UINT)g_pendingMipPitch[i], 0);
        c->GenerateMips(t.srv);
    }
    g_pendingMip.clear(); g_pendingMipData.clear(); g_pendingMipPitch.clear();
    std::vector<DrawCmd> cmds = fr.cmds; float clear[4]; memcpy(clear, fr.clear, sizeof(clear)); int forW = fr.w, forH = fr.h;
    ReleaseSRWLockExclusive(&g_lock);

    SavedState st; Save(c, st);
    ID3D11RenderTargetView* camRTV = st.rtv[0];
    if (!camRTV || st.nvp == 0)
    {
        static int warned = 0; if (warned++ < 3) Log("event fired with no render target/viewport bound (rtv %p, viewports %u): frame skipped", (void*)camRTV, st.nvp);
        Restore(c, st); c->Release(); return;
    }
    D3D11_VIEWPORT camVP = st.vp[0];
    UINT w = (UINT)camVP.Width, h = (UINT)camVP.Height;
    if (w == h && forW != forH) { Restore(c, st); c->Release(); return; }        // a face of KSP's reflection cube (2048 x 2048): not worth six skies
    if (w == 0 || h == 0 || !EnsureHDR(w, h)) { Restore(c, st); c->Release(); return; }

    D3D11_VIEWPORT vp = { 0, 0, (float)w, (float)h, 0, 1 };
    // Unity renders into render textures upside down on D3D (GL texture convention) and straight into the swap chain
    // back buffer: flip the composite unless the bound target is the back buffer. sRGB views encode on write.
    SysCB sys = {}; sys.flipY = 1; sys.width = (float)w; sys.height = (float)h; sys.vpX = camVP.TopLeftX; sys.vpY = camVP.TopLeftY; sys.frame = (float)g_frames;
    {
        ID3D11Resource* res = nullptr; camRTV->GetResource(&res);
        if (res)
        {
            IDXGIResource* dr = nullptr;
            if (SUCCEEDED(res->QueryInterface(__uuidof(IDXGIResource), (void**)&dr)) && dr)
            {
                DXGI_USAGE u = 0; if (SUCCEEDED(dr->GetUsage(&u)) && (u & DXGI_USAGE_BACK_BUFFER)) sys.flipY = 0;
                dr->Release();
            }
            res->Release();
        }
        if (g_flipMode >= 0) sys.flipY = (float)g_flipMode;
        D3D11_RENDER_TARGET_VIEW_DESC rd; camRTV->GetDesc(&rd);
        sys.srgb = (rd.Format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB || rd.Format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB) ? 1.0f : 0.0f;
        static int lastFlip = -1, lastFmt = -1;
        if ((int)sys.flipY != lastFlip || (int)rd.Format != lastFmt)
        {
            lastFlip = (int)sys.flipY; lastFmt = (int)rd.Format;
            Log("camera target %ux%u at (%.0f,%.0f) format %d msaa-view %d -> flipY %d srgb %d", w, h, camVP.TopLeftX, camVP.TopLeftY, (int)rd.Format,
                rd.ViewDimension == D3D11_RTV_DIMENSION_TEXTURE2DMS ? 1 : 0, (int)sys.flipY, (int)sys.srgb);
        }
    }
    {
        D3D11_MAPPED_SUBRESOURCE m;
        if (SUCCEEDED(c->Map(g_sysCB, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, &sys, sizeof(sys)); c->Unmap(g_sysCB, 0); }
    }
    RunBake(c);
    ID3D11ShaderResourceView* nullSRV[4] = {};
    c->PSSetShaderResources(0, 4, nullSRV);
    c->OMSetRenderTargets(1, &g_hdrRTV, nullptr);
    c->ClearRenderTargetView(g_hdrRTV, clear);
    c->RSSetViewports(1, &vp);
    c->RSSetState(g_rs); c->OMSetDepthStencilState(g_ds, 0);
    c->HSSetShader(nullptr, nullptr, 0); c->DSSetShader(nullptr, nullptr, 0);
    c->PSSetSamplers(0, 2, g_samp);
    c->IASetIndexBuffer(nullptr, DXGI_FORMAT_UNKNOWN, 0);
    int curTarget = 0;
    for (const DrawCmd& d : cmds)
    {
        if (d.kind == 3)
        {
            RunBloom(c, d.cb);
            curTarget = -12345;                                              // force the next draw to rebind its target
            continue;
        }
        if (d.kind != 2 && (d.prog < 0 || d.prog >= (int)g_progs.size())) continue;
        if (d.target != curTarget)
        {
            ID3D11RenderTargetView* rtv = nullptr; D3D11_VIEWPORT tvp = vp;
            if (d.target == 1) { rtv = camRTV; tvp = camVP; }
            else if (d.target >= 1000)
            {
                int ti = (d.target - 1000) / 6, fi = (d.target - 1000) % 6;
                if (ti < 0 || ti >= (int)g_texs.size() || !g_texs[ti].face[fi]) continue;
                rtv = g_texs[ti].face[fi]; tvp.TopLeftX = 0; tvp.TopLeftY = 0; tvp.Width = tvp.Height = (float)g_texs[ti].size; tvp.MinDepth = 0; tvp.MaxDepth = 1;
            }
            else rtv = g_hdrRTV;
            curTarget = d.target;
            c->PSSetShaderResources(0, 4, nullSRV); c->VSSetShaderResources(0, 1, nullSRV);
            c->OMSetRenderTargets(1, &rtv, nullptr); c->RSSetViewports(1, &tvp);
        }
        if (d.kind == 2)
        {
            ID3D11RenderTargetView* cur = nullptr; c->OMGetRenderTargets(1, &cur, nullptr);
            if (cur) { c->ClearRenderTargetView(cur, d.clear); cur->Release(); }
            continue;
        }
        const Program& p = g_progs[d.prog];
        D3D11_MAPPED_SUBRESOURCE m;
        if (d.cbBytes && SUCCEEDED(c->Map(g_cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, d.cb, d.cbBytes); c->Unmap(g_cb, 0); }
        c->VSSetShader(p.vs, nullptr, 0); c->GSSetShader(p.gs, nullptr, 0); c->PSSetShader(p.ps, nullptr, 0);
        ID3D11Buffer* cbs[2] = { g_cb, g_sysCB };
        c->VSSetConstantBuffers(0, 2, cbs); c->GSSetConstantBuffers(0, 2, cbs); c->PSSetConstantBuffers(0, 2, cbs);
        ID3D11ShaderResourceView* srv[4];
        for (int i = 0; i < 4; i++)
        {
            int t = d.tex[i];
            srv[i] = t == -2 ? g_hdrSRV : t == -3 ? g_bloomSRV : (t >= 0 && t < (int)g_texs.size() ? g_texs[t].srv : nullptr);   // -2 HDR layer, -3 bloom
        }
        c->PSSetShaderResources(0, 4, srv); c->VSSetShaderResources(0, 1, srv);
        FLOAT bf[4] = {0, 0, 0, 0};
        c->OMSetBlendState(g_blend[d.blend >= 0 && d.blend < BLEND_COUNT ? d.blend : 0], bf, 0xffffffff);
        c->IASetPrimitiveTopology(d.topo == 0 ? D3D11_PRIMITIVE_TOPOLOGY_POINTLIST : d.topo == 1 ? D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST : D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        UINT count = (UINT)d.count;
        if (d.vb >= 0 && d.vb < (int)g_vbs.size())
        {
            VB* v = g_vbs[d.vb]; UINT off = 0;
            c->IASetInputLayout(p.il); c->IASetVertexBuffers(0, 1, &v->buf, &v->stride, &off);
            if (d.count < 0) count = v->count;
            if ((UINT)d.first + count > v->count) count = v->count > (UINT)d.first ? v->count - d.first : 0;
        }
        else { c->IASetInputLayout(nullptr); ID3D11Buffer* nb = nullptr; UINT z = 0; c->IASetVertexBuffers(0, 1, &nb, &z, &z); }
        if (d.kind == 1)
        {
            if (d.ib < 0 || d.ib >= (int)g_ibs.size()) continue;
            IB* b = g_ibs[d.ib];
            UINT n = d.count < 0 ? b->count : (UINT)d.count;
            if ((UINT)d.first + n > b->count) n = b->count > (UINT)d.first ? b->count - d.first : 0;
            c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            c->IASetIndexBuffer(b->buf, DXGI_FORMAT_R32_UINT, 0);
            if (n) c->DrawIndexed(n, (UINT)d.first, 0);
            c->IASetIndexBuffer(nullptr, DXGI_FORMAT_UNKNOWN, 0);
        }
        else if (count) c->Draw(count, (UINT)d.first);
    }
    c->PSSetShaderResources(0, 4, nullSRV);
    Restore(c, st);
    c->Release();
    if (g_frames++ == 0) Log("first frame rendered: %ux%u, %d draws", w, h, (int)cmds.size());
}

// One picture laid over whatever is bound right now, times it (the ground's shadows over Unity's shadow picture of the screen).
// The pointers are Unity's own textures (ID3D11Resource*), one float per point.
struct Over { int prog, cbBytes; void* tex[4]; unsigned char cb[1]; };
static void DrawOver(const Over* o)
{
    if (!g_dev || !o || o->prog < 0 || o->prog >= (int)g_progs.size() || o->cbBytes > (int)CB_BYTES) return;
    ID3D11DeviceContext* c = nullptr; g_dev->GetImmediateContext(&c); if (!c) return; SavedState st; Save(c, st);
    if (st.rtv[0] && st.nvp > 0)
    {
        ID3D11ShaderResourceView* srv[4] = {}; bool ok = true;
        for (int i = 0; i < 4 && ok; i++)
        {
            if (!o->tex[i]) continue; ID3D11Texture2D* t = nullptr; if (FAILED(((IUnknown*)o->tex[i])->QueryInterface(__uuidof(ID3D11Texture2D), (void**)&t)) || !t) { ok = false; break; }
            D3D11_TEXTURE2D_DESC td; t->GetDesc(&td); D3D11_SHADER_RESOURCE_VIEW_DESC sd = {}; sd.Format = td.Format == DXGI_FORMAT_R32_TYPELESS ? DXGI_FORMAT_R32_FLOAT : td.Format; sd.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D; sd.Texture2D.MipLevels = 1;
            if (FAILED(g_dev->CreateShaderResourceView(t, &sd, &srv[i]))) { SetErr("over: no view of texture %d (format %d)", i, (int)td.Format); ok = false; } t->Release();
        }
        if (ok)
        {
            const Program& p = g_progs[o->prog]; SysCB sys = {}; sys.flipY = 1; sys.width = st.vp[0].Width; sys.height = st.vp[0].Height; sys.vpX = st.vp[0].TopLeftX; sys.vpY = st.vp[0].TopLeftY; D3D11_MAPPED_SUBRESOURCE m;
            if (SUCCEEDED(c->Map(g_sysCB, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, &sys, sizeof(sys)); c->Unmap(g_sysCB, 0); }
            if (SUCCEEDED(c->Map(g_cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) { memcpy(m.pData, o->cb, o->cbBytes); c->Unmap(g_cb, 0); }
            c->OMSetRenderTargets(1, &st.rtv[0], nullptr); c->RSSetState(g_rs); c->OMSetDepthStencilState(g_ds, 0); FLOAT bf[4] = {0, 0, 0, 0}; c->OMSetBlendState(g_blend[BLEND_MUL], bf, 0xffffffff);
            c->HSSetShader(nullptr, nullptr, 0); c->DSSetShader(nullptr, nullptr, 0); c->VSSetShader(p.vs, nullptr, 0); c->GSSetShader(nullptr, nullptr, 0); c->PSSetShader(p.ps, nullptr, 0);
            ID3D11Buffer* cbs[2] = { g_cb, g_sysCB }; c->VSSetConstantBuffers(0, 2, cbs); c->PSSetConstantBuffers(0, 2, cbs); c->PSSetShaderResources(0, 4, srv); c->PSSetSamplers(0, 2, g_samp);
            c->IASetInputLayout(nullptr); ID3D11Buffer* nb = nullptr; UINT z = 0; c->IASetVertexBuffers(0, 1, &nb, &z, &z); c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST); c->Draw(3, 0);
            ID3D11ShaderResourceView* none[4] = {}; c->PSSetShaderResources(0, 4, none);
        }
        for (int i = 0; i < 4; i++) if (srv[i]) srv[i]->Release();
    }
    Restore(c, st); c->Release();
}

// Broken numbers (not a number, endless) out of Unity's pictures: a copy is looked through, and only where one stands is 0 written.
// count 0: whatever is bound right now; else the pictures given.
struct Clean { int prog, count; void* tex[32]; };
struct Scratch { UINT w = 0, h = 0; DXGI_FORMAT f = DXGI_FORMAT_UNKNOWN; ID3D11Texture2D* t = nullptr; ID3D11ShaderResourceView* srv = nullptr; int used = 0; };
static Scratch g_scratch[12]; static int g_cleanNo = 0;
static Scratch* GetScratch(UINT w, UINT h, DXGI_FORMAT f)
{
    Scratch* old = &g_scratch[0]; for (Scratch& s : g_scratch) { if (s.t && s.w == w && s.h == h && s.f == f) { s.used = ++g_cleanNo; return &s; } if (s.used < old->used) old = &s; }
    if (old->srv) old->srv->Release(); if (old->t) old->t->Release(); *old = Scratch();
    D3D11_TEXTURE2D_DESC td = {}; td.Width = w; td.Height = h; td.MipLevels = 1; td.ArraySize = 1; td.Format = f; td.SampleDesc.Count = 1; td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    if (FAILED(g_dev->CreateTexture2D(&td, nullptr, &old->t)) || FAILED(g_dev->CreateShaderResourceView(old->t, nullptr, &old->srv))) { if (old->t) old->t->Release(); *old = Scratch(); return nullptr; }
    old->w = w; old->h = h; old->f = f; old->used = ++g_cleanNo; return old;
}
static bool FloatFormat(DXGI_FORMAT f)
{
    switch (f) { case DXGI_FORMAT_R16G16B16A16_FLOAT: case DXGI_FORMAT_R32G32B32A32_FLOAT: case DXGI_FORMAT_R11G11B10_FLOAT: case DXGI_FORMAT_R16G16_FLOAT: case DXGI_FORMAT_R32G32_FLOAT: case DXGI_FORMAT_R16_FLOAT: case DXGI_FORMAT_R32_FLOAT: return true; default: return false; }
}
static DXGI_FORMAT Typed(DXGI_FORMAT f) { return f == DXGI_FORMAT_R16G16B16A16_TYPELESS ? DXGI_FORMAT_R16G16B16A16_FLOAT : f == DXGI_FORMAT_R32G32B32A32_TYPELESS ? DXGI_FORMAT_R32G32B32A32_FLOAT : f == DXGI_FORMAT_R16G16_TYPELESS ? DXGI_FORMAT_R16G16_FLOAT : f == DXGI_FORMAT_R32G32_TYPELESS ? DXGI_FORMAT_R32G32_FLOAT : f == DXGI_FORMAT_R16_TYPELESS ? DXGI_FORMAT_R16_FLOAT : f == DXGI_FORMAT_R32_TYPELESS ? DXGI_FORMAT_R32_FLOAT : f; }
static void CleanOne(ID3D11DeviceContext* c, ID3D11Texture2D* t, UINT mip, UINT slice, ID3D11RenderTargetView* rtv)
{
    D3D11_TEXTURE2D_DESC td; t->GetDesc(&td); DXGI_FORMAT f = Typed(td.Format); if (td.SampleDesc.Count != 1 || !FloatFormat(f) || !(td.BindFlags & D3D11_BIND_RENDER_TARGET)) return; UINT w = td.Width >> mip, h = td.Height >> mip; if (w < 1) w = 1; if (h < 1) h = 1;
    ID3D11RenderTargetView* own = nullptr; if (!rtv) { D3D11_RENDER_TARGET_VIEW_DESC rd = {}; rd.Format = f; rd.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D; if (FAILED(g_dev->CreateRenderTargetView(t, &rd, &own))) return; rtv = own; }
    Scratch* s = GetScratch(w, h, f); if (s)
    {
        ID3D11ShaderResourceView* no = nullptr; c->PSSetShaderResources(0, 1, &no); ID3D11RenderTargetView* none = nullptr; c->OMSetRenderTargets(1, &none, nullptr); c->CopySubresourceRegion(s->t, 0, 0, 0, 0, t, D3D11CalcSubresource(mip, slice, td.MipLevels), nullptr);
        c->OMSetRenderTargets(1, &rtv, nullptr); D3D11_VIEWPORT v = { 0, 0, (float)w, (float)h, 0, 1 }; c->RSSetViewports(1, &v); c->PSSetShaderResources(0, 1, &s->srv); c->Draw(3, 0);
    }
    if (own) own->Release();
}
static void DrawClean(const Clean* o)
{
    if (!g_dev || !o || o->prog < 0 || o->prog >= (int)g_progs.size()) return;
    ID3D11DeviceContext* c = nullptr; g_dev->GetImmediateContext(&c); if (!c) return; SavedState st; Save(c, st); const Program& p = g_progs[o->prog];
    c->RSSetState(g_rs); c->OMSetDepthStencilState(g_ds, 0); FLOAT bf[4] = {0, 0, 0, 0}; c->OMSetBlendState(g_blend[BLEND_OPAQUE], bf, 0xffffffff); c->HSSetShader(nullptr, nullptr, 0); c->DSSetShader(nullptr, nullptr, 0); c->VSSetShader(p.vs, nullptr, 0); c->GSSetShader(nullptr, nullptr, 0); c->PSSetShader(p.ps, nullptr, 0);
    c->IASetInputLayout(nullptr); ID3D11Buffer* nb = nullptr; UINT z = 0; c->IASetVertexBuffers(0, 1, &nb, &z, &z); c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    if (o->count == 0) for (int i = 0; i < 8; i++)
    {
        if (!st.rtv[i]) continue; D3D11_RENDER_TARGET_VIEW_DESC rd; st.rtv[i]->GetDesc(&rd); UINT mip = 0, slice = 0; if (rd.ViewDimension == D3D11_RTV_DIMENSION_TEXTURE2D) mip = rd.Texture2D.MipSlice; else if (rd.ViewDimension == D3D11_RTV_DIMENSION_TEXTURE2DARRAY && rd.Texture2DArray.ArraySize == 1) { mip = rd.Texture2DArray.MipSlice; slice = rd.Texture2DArray.FirstArraySlice; } else continue;
        ID3D11Resource* r = nullptr; st.rtv[i]->GetResource(&r); ID3D11Texture2D* t = nullptr; if (r) { r->QueryInterface(__uuidof(ID3D11Texture2D), (void**)&t); r->Release(); } if (t) { CleanOne(c, t, mip, slice, st.rtv[i]); t->Release(); }
    }
    for (int i = 0; i < o->count && i < 32; i++) { ID3D11Texture2D* t = nullptr; if (o->tex[i] && SUCCEEDED(((IUnknown*)o->tex[i])->QueryInterface(__uuidof(ID3D11Texture2D), (void**)&t)) && t) { CleanOne(c, t, 0, 0, nullptr); t->Release(); } }
    ID3D11ShaderResourceView* no = nullptr; c->PSSetShaderResources(0, 1, &no); Restore(c, st); c->Release();
}

static void __stdcall OnRenderEvent(int eventId)
{
    if (eventId == 0x5E01) RenderFrame(-1);
}
static void __stdcall OnRenderEventAndData(int eventId, void* data)
{
    if (eventId == 0x5E01) RenderFrame((int)(intptr_t)data);
    else if (eventId == 0x5E02) DrawOver((const Over*)data);
    else if (eventId == 0x5E03) DrawClean((const Clean*)data);
}

EXPORT void* KCR_GetRenderEventFunc() { return (void*)&OnRenderEvent; }
EXPORT void* KCR_GetRenderEventAndDataFunc() { return (void*)&OnRenderEventAndData; }
EXPORT int KCR_FramesRendered() { return g_frames; }

BOOL WINAPI DllMain(HINSTANCE, DWORD, LPVOID) { return TRUE; }
