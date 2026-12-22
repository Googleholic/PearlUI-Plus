// PearGlass64.dll: draws the glass behind PearUI's menus and popups.
//
// src/PearUI/Shell/LiquidLens.cs gets a live picture of the desktop without the popup (DWM -> Windows.Graphics.Capture, on the GPU) and
// hands each frame to PearGlassFrame. One shader pass turns it into glass and presents it to a swap chain under the popup. Nothing is read
// back to the CPU, and nothing is drawn while neither the picture nor the popup changes.
//
// Drawing the same effect with stacked composition visuals brought the whole desktop from 144 to 32 fps: DWM redraws everything behind a
// popup once for every visual that shows it. Here the picture is used once.

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11_4.h>
#include <dxgi1_3.h>
#include <wrl/client.h>
#include <algorithm>
#include <cstring>
#include <mutex>
#include <new>
#include "Full.h"
#include "Blur.h"
#include "Draw.h"
#include "Differs.h"

using Microsoft::WRL::ComPtr;

namespace
{
constexpr UINT MaxCards = 24;

struct Card { float x, y, halfW, halfH, radius, frost, unused[2]; };   // the same as in PearGlass.hlsl

struct Constants
{
    float width, height, scale, shadow;
    float stepX, stepY, sigma;
    UINT count;
    float night, unused[3];
    Card cards[MaxCards];
};

std::mutex g_lock;   // the device context is shared: frames come from capture threads, layouts from the UI thread
ComPtr<ID3D11Device> g_device;
ComPtr<ID3D11DeviceContext> g_context;
ComPtr<ID3D11VertexShader> g_full;
ComPtr<ID3D11PixelShader> g_blur, g_draw, g_differs;
ComPtr<ID3D11Query> g_any;
ComPtr<ID3D11Fence> g_done;   // both null when this Windows has no fences for Direct3D 11
ComPtr<ID3D11DeviceContext4> g_signal;
UINT64 g_asked = 0;
HANDLE g_answered = nullptr;
ComPtr<ID3D11SamplerState> g_smooth;
ComPtr<ID3D11Buffer> g_constants;

struct Target
{
    ComPtr<ID3D11Texture2D> texture;
    ComPtr<ID3D11ShaderResourceView> view;
    ComPtr<ID3D11RenderTargetView> target;
    UINT width = 0, height = 0;

    HRESULT Size(UINT w, UINT h, UINT mips)
    {
        if (texture && width == w && height == h) return S_OK;
        texture.Reset(); view.Reset(); target.Reset();
        D3D11_TEXTURE2D_DESC d = {};
        d.Width = w; d.Height = h; d.MipLevels = mips; d.ArraySize = 1;
        d.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        d.SampleDesc.Count = 1;
        d.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
        d.MiscFlags = mips > 1 ? D3D11_RESOURCE_MISC_GENERATE_MIPS : 0;
        HRESULT hr = g_device->CreateTexture2D(&d, nullptr, &texture);
        if (SUCCEEDED(hr)) hr = g_device->CreateShaderResourceView(texture.Get(), nullptr, &view);
        if (SUCCEEDED(hr)) hr = g_device->CreateRenderTargetView(texture.Get(), nullptr, &target);
        if (FAILED(hr)) { texture.Reset(); return hr; }
        width = w; height = h;
        return S_OK;
    }
};

struct Glass
{
    ComPtr<IDXGISwapChain1> chain;
    UINT width = 0, height = 0;
    Target picture, half, frost;
    Constants values = {};
    bool ready = false;   // a picture has arrived
    ComPtr<ID3D11Device> madeWith;   // kept, so its address is never used again for a new one

    /// The graphics driver restarted and another glass has opened the new device: this one's pictures belong to the old one and must not be mixed
    /// with it. Its popup makes a new glass at the next Show.
    bool Stale() const { return !g_device || madeWith != g_device; }

    void Pass(ID3D11PixelShader* shader, ID3D11RenderTargetView* to, UINT w, UINT h, ID3D11ShaderResourceView* a, ID3D11ShaderResourceView* b)
    {
        D3D11_MAPPED_SUBRESOURCE m;
        if (SUCCEEDED(g_context->Map(g_constants.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &m)))
        {
            std::memcpy(m.pData, &values, sizeof values);
            g_context->Unmap(g_constants.Get(), 0);
        }
        ID3D11ShaderResourceView* none[2] = {};
        g_context->PSSetShaderResources(0, 2, none);
        g_context->OMSetRenderTargets(1, &to, nullptr);
        D3D11_VIEWPORT v = { 0, 0, (float)w, (float)h, 0, 1 };
        g_context->RSSetViewports(1, &v);
        ID3D11ShaderResourceView* views[2] = { a, b };
        g_context->PSSetShaderResources(0, 2, views);
        g_context->PSSetShader(shader, nullptr, 0);
        g_context->Draw(3, 0);
    }

    void Frosted()
    {
        UINT w = std::max(width / 4, 1u), h = std::max(height / 4, 1u);
        if (FAILED(half.Size(w, h, 1)) || FAILED(frost.Size(w, h, 1))) return;
        values.sigma = std::clamp(9.0f * values.scale / 4, 1.0f, 9.0f);
        values.stepX = 1.0f / w; values.stepY = 0;
        Pass(g_blur.Get(), half.target.Get(), w, h, picture.view.Get(), nullptr);
        values.stepX = 0; values.stepY = 1.0f / h;
        Pass(g_blur.Get(), frost.target.Get(), w, h, half.view.Get(), nullptr);
    }

    void Prepare()
    {
        g_context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        g_context->VSSetShader(g_full.Get(), nullptr, 0);
        g_context->PSSetSamplers(0, 1, g_smooth.GetAddressOf());
        g_context->PSSetConstantBuffers(0, 1, g_constants.GetAddressOf());
    }

    /// Whether anything behind the glass changed. Presenting makes DWM send a new picture, so without this glass that stays on screen (the
    /// Dock) would redraw itself for ever; it also leaves the glass alone while something moves elsewhere on the screen.
    bool Changed(ID3D11Texture2D* next)
    {
        ComPtr<ID3D11ShaderResourceView> view;
        if (!ready || FAILED(g_device->CreateShaderResourceView(next, nullptr, &view))) return true;
        Prepare();
        g_context->Begin(g_any.Get());
        Pass(g_differs.Get(), nullptr, width, height, picture.view.Get(), view.Get());
        g_context->End(g_any.Get());
        ID3D11ShaderResourceView* none[2] = {};
        g_context->PSSetShaderResources(0, 2, none);
        BOOL any = TRUE;
        HRESULT hr;
        // The graphics card says when it is done, so this thread sleeps once instead of asking again and again (this runs all day for the Dock).
        // After 30 ms the picture simply counts as new.
        if (g_done && SUCCEEDED(g_signal->Signal(g_done.Get(), ++g_asked)) && SUCCEEDED(g_done->SetEventOnCompletion(g_asked, g_answered)))
        {
            g_context->Flush();
            WaitForSingleObject(g_answered, 30);
        }
        for (int i = 0; (hr = g_context->GetData(g_any.Get(), &any, sizeof any, 0)) == S_FALSE && !g_done && i < 130; i++)
            if (i >= 100) Sleep(1); else if (i > 50) SwitchToThread();
        return hr != S_OK || any;
    }

    HRESULT Present(bool newPicture)
    {
        if (!ready || !values.count) return S_FALSE;
        Prepare();
        if (newPicture) Frosted();

        ComPtr<ID3D11Texture2D> back;
        ComPtr<ID3D11RenderTargetView> target;
        HRESULT hr = chain->GetBuffer(0, IID_PPV_ARGS(&back));
        if (SUCCEEDED(hr)) hr = g_device->CreateRenderTargetView(back.Get(), nullptr, &target);
        if (FAILED(hr)) return hr;
        Pass(g_draw.Get(), target.Get(), width, height, picture.view.Get(), frost.view.Get());
        ID3D11RenderTargetView* none = nullptr;
        g_context->OMSetRenderTargets(1, &none, nullptr);
        return chain->Present(0, 0);   // never waits: the newest picture wins, and the popup's own thread is not held up
    }
};

HRESULT CreateDevice()
{
    if (g_device && SUCCEEDED(g_device->GetDeviceRemovedReason())) return S_OK;
    g_device.Reset(); g_context.Reset(); g_done.Reset(); g_signal.Reset();
    // The few triangles of the glass don't need the driver's own worker threads: about 35 fewer. (One that wakes up now and then stays.)
    HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_PREVENT_INTERNAL_THREADING_OPTIMIZATIONS, nullptr, 0, D3D11_SDK_VERSION, &g_device, nullptr, &g_context);
    if (FAILED(hr)) return hr;
    ComPtr<ID3D11Multithread> threads;   // the capture uses the same device from its own thread
    if (SUCCEEDED(g_context.As(&threads))) threads->SetMultithreadProtected(TRUE);
    ComPtr<ID3D11Device5> fences;
    if (!g_answered) g_answered = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    g_asked = 0;
    if (!g_answered || FAILED(g_device.As(&fences)) || FAILED(g_context.As(&g_signal)) || FAILED(fences->CreateFence(0, D3D11_FENCE_FLAG_NONE, IID_PPV_ARGS(&g_done)))) g_done.Reset();

    hr = g_device->CreateVertexShader(g_Full, sizeof g_Full, nullptr, g_full.ReleaseAndGetAddressOf());
    if (SUCCEEDED(hr)) hr = g_device->CreatePixelShader(g_Blur, sizeof g_Blur, nullptr, g_blur.ReleaseAndGetAddressOf());
    if (SUCCEEDED(hr)) hr = g_device->CreatePixelShader(g_Draw, sizeof g_Draw, nullptr, g_draw.ReleaseAndGetAddressOf());
    if (SUCCEEDED(hr)) hr = g_device->CreatePixelShader(g_Differs, sizeof g_Differs, nullptr, g_differs.ReleaseAndGetAddressOf());
    D3D11_QUERY_DESC q = { D3D11_QUERY_OCCLUSION_PREDICATE, 0 };
    if (SUCCEEDED(hr)) hr = g_device->CreateQuery(&q, g_any.ReleaseAndGetAddressOf());
    D3D11_SAMPLER_DESC s = {};
    s.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    s.AddressU = s.AddressV = s.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    s.MaxLOD = D3D11_FLOAT32_MAX;
    if (SUCCEEDED(hr)) hr = g_device->CreateSamplerState(&s, g_smooth.ReleaseAndGetAddressOf());
    D3D11_BUFFER_DESC b = { sizeof(Constants), D3D11_USAGE_DYNAMIC, D3D11_BIND_CONSTANT_BUFFER, D3D11_CPU_ACCESS_WRITE, 0, 0 };
    if (SUCCEEDED(hr)) hr = g_device->CreateBuffer(&b, nullptr, g_constants.ReleaseAndGetAddressOf());
    if (FAILED(hr)) g_device.Reset();
    return hr;
}
}

#define EXPORT extern "C" __declspec(dllexport)

/// The device everything is drawn with (made on first use, and again after the graphics driver restarted). The caller releases it.
EXPORT HRESULT __stdcall PearGlassDevice(IDXGIDevice** device)
{
    std::lock_guard<std::mutex> hold(g_lock);
    HRESULT hr = CreateDevice();
    return FAILED(hr) ? hr : g_device->QueryInterface(IID_PPV_ARGS(device));
}

EXPORT HRESULT __stdcall PearGlassCreate(UINT width, UINT height, Glass** result, IUnknown** chain)
{
    std::lock_guard<std::mutex> hold(g_lock);
    HRESULT hr = CreateDevice();
    if (FAILED(hr)) return hr;
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    ComPtr<IDXGIFactory2> factory;
    hr = g_device.As(&dxgi);
    if (SUCCEEDED(hr)) hr = dxgi->GetAdapter(&adapter);
    if (SUCCEEDED(hr)) hr = adapter->GetParent(IID_PPV_ARGS(&factory));
    if (FAILED(hr)) return hr;

    auto g = new (std::nothrow) Glass;
    if (!g) return E_OUTOFMEMORY;
    DXGI_SWAP_CHAIN_DESC1 d = {};
    d.Width = g->width = std::max(width, 1u);
    d.Height = g->height = std::max(height, 1u);
    d.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    d.SampleDesc.Count = 1;
    d.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    d.BufferCount = 3;
    d.Scaling = DXGI_SCALING_STRETCH;
    d.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
    d.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
    hr = factory->CreateSwapChainForComposition(g_device.Get(), &d, nullptr, &g->chain);
    if (FAILED(hr)) { delete g; return hr; }
    g->madeWith = g_device;
    *result = g;
    *chain = g->chain.Get();
    (*chain)->AddRef();
    return S_OK;
}

/// Where the pieces of glass are (px in the window), and how large the window is.
EXPORT HRESULT __stdcall PearGlassLayout(Glass* g, UINT width, UINT height, float scale, float shadow, float night, const Card* cards, UINT count)
{
    std::lock_guard<std::mutex> hold(g_lock);
    if (g->Stale()) return DXGI_ERROR_DEVICE_REMOVED;
    width = std::max(width, 1u); height = std::max(height, 1u);
    if (width != g->width || height != g->height)
    {
        HRESULT hr = g->chain->ResizeBuffers(0, width, height, DXGI_FORMAT_UNKNOWN, 0);
        if (FAILED(hr)) return hr;
        g->width = width; g->height = height;
        g->ready = false;   // the next picture has the new size
    }
    auto& v = g->values;
    v.width = (float)width; v.height = (float)height; v.scale = scale; v.shadow = shadow; v.night = night;
    v.count = std::min(count, MaxCards);
    std::memcpy(v.cards, cards, v.count * sizeof(Card));
    return g->Present(false);
}

/// A new picture of what is behind the window.
EXPORT HRESULT __stdcall PearGlassFrame(Glass* g, ID3D11Texture2D* picture)
{
    std::lock_guard<std::mutex> hold(g_lock);
    if (g->Stale()) return DXGI_ERROR_DEVICE_REMOVED;
    D3D11_TEXTURE2D_DESC d;
    picture->GetDesc(&d);
    if (d.Width != g->width || d.Height != g->height) return S_FALSE;   // from before a resize
    if (!g->Changed(picture)) return S_FALSE;
    HRESULT hr = g->picture.Size(d.Width, d.Height, d.Width >= 8 && d.Height >= 8 ? 4 : 1);
    if (FAILED(hr)) return hr;
    g_context->CopySubresourceRegion(g->picture.texture.Get(), 0, 0, 0, 0, picture, 0, nullptr);
    g_context->GenerateMips(g->picture.view.Get());
    g->ready = true;
    return g->Present(true);
}

/// The popup was hidden: what is behind it will be different the next time, so don't show the old picture then.
EXPORT void __stdcall PearGlassForget(Glass* g)
{
    std::lock_guard<std::mutex> hold(g_lock);
    g->ready = false;
}

EXPORT void __stdcall PearGlassDestroy(Glass* g)
{
    std::lock_guard<std::mutex> hold(g_lock);
    delete g;
}
