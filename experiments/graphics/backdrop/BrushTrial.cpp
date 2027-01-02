// Disposable x64 harness only. Uses the installed Windows SDK, no Win2D package.
#define NOMINMAX
#include <windows.h>
#include <dwmapi.h>
#include <d2d1effects.h>
#include <DispatcherQueue.h>
#include <windows.graphics.effects.interop.h>
#include <windows.ui.composition.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Numerics.h>
#include <winrt/Windows.Graphics.Effects.h>
#include <winrt/Windows.System.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Composition.Desktop.h>
#include <winrt/Windows.UI.Composition.h>
#include <memory>

namespace fx = winrt::Windows::Graphics::Effects;
namespace abi = ABI::Windows::Graphics::Effects;
namespace comp = winrt::Windows::UI::Composition;
namespace sys = winrt::Windows::System;
namespace native = ABI::Windows::UI::Composition::Desktop;

// A fixed, non-animated D2D matrix. Alpha is supplied by the ordinary Shade.
struct Lift : winrt::implements<Lift, fx::IGraphicsEffect, fx::IGraphicsEffectSource, abi::IGraphicsEffectD2D1Interop>
{
    fx::IGraphicsEffectSource input{ comp::CompositionEffectSourceParameter{L"source"} };
    winrt::hstring name{L"Lift"};
    winrt::hstring Name() const { return name; }
    void Name(winrt::hstring const& value) { name = value; }
    HRESULT STDMETHODCALLTYPE GetEffectId(GUID* id) noexcept override { *id = CLSID_D2D1ColorMatrix; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetSourceCount(UINT* count) noexcept override { *count = 1; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetSource(UINT n, abi::IGraphicsEffectSource** value) noexcept override
    {
        if (n != 0) return E_BOUNDS;
        winrt::copy_to_abi(input, *reinterpret_cast<void**>(value));
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetNamedPropertyMapping(LPCWSTR, UINT*, abi::GRAPHICS_EFFECT_PROPERTY_MAPPING*) noexcept override
    { return E_INVALIDARG; }
    HRESULT STDMETHODCALLTYPE GetPropertyCount(UINT* count) noexcept override { *count = 3; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetProperty(UINT n, ABI::Windows::Foundation::IPropertyValue** value) noexcept override try
    {
        using namespace winrt::Windows::Foundation;
        float matrix[] = { 2,0,0,0, 0,2,0,0, 0,0,2,0, 0,0,0,1, 0,0,0,0 };
        winrt::Windows::Foundation::IInspectable prop{nullptr};
        switch (n)
        {
        case D2D1_COLORMATRIX_PROP_COLOR_MATRIX: prop = PropertyValue::CreateSingleArray(matrix); break;
        case D2D1_COLORMATRIX_PROP_ALPHA_MODE: prop = PropertyValue::CreateUInt32(D2D1_COLORMATRIX_ALPHA_MODE_PREMULTIPLIED); break;
        case D2D1_COLORMATRIX_PROP_CLAMP_OUTPUT: prop = PropertyValue::CreateBoolean(true); break;
        default: return E_BOUNDS;
        }
        auto result = prop.as<IPropertyValue>();
        *value = reinterpret_cast<ABI::Windows::Foundation::IPropertyValue*>(winrt::detach_abi(result));
        return S_OK;
    }
    catch (...) { return winrt::to_hresult(); }
};

struct Probe
{
    HTHUMBNAIL thumbnail{};
    comp::Desktop::DesktopWindowTarget target{nullptr};
    ~Probe()
    {
        if (thumbnail) DwmUnregisterThumbnail(thumbnail);
        if (target) try { target.Close(); } catch (...) {}
    }
};

// Each test has one STA and exits after completing its suite.
extern "C" __declspec(dllexport) HRESULT AttachBrush(HWND host, HWND source, int width, int height,
    int mode, Probe** result, int* stage) noexcept try
{
    *result = nullptr;
    *stage = 1;
    static const bool initialized = [] {
        winrt::init_apartment(winrt::apartment_type::single_threaded);
        return true;
    }();
    static sys::DispatcherQueueController queue{nullptr};
    if (!sys::DispatcherQueue::GetForCurrentThread())
    {
        DispatcherQueueOptions options{ sizeof(DispatcherQueueOptions), DQTYPE_THREAD_CURRENT, DQTAT_COM_STA };
        winrt::check_hresult(CreateDispatcherQueueController(options,
            reinterpret_cast<ABI::Windows::System::IDispatcherQueueController**>(winrt::put_abi(queue))));
    }
    auto probe = std::make_unique<Probe>();
    *stage = 2;
    if ((mode & 1) != 0)
    {
        BOOL enable = TRUE;
        winrt::check_hresult(DwmSetWindowAttribute(host, DWMWA_USE_HOSTBACKDROPBRUSH, &enable, sizeof enable));
    }
    else if (mode != 4)
    {
        winrt::check_hresult(DwmRegisterThumbnail(host, source, &probe->thumbnail));
        SIZE size{};
        winrt::check_hresult(DwmQueryThumbnailSourceSize(probe->thumbnail, &size));
        if (size.cx != width || size.cy != height) return E_INVALIDARG;
        DWM_THUMBNAIL_PROPERTIES props{};
        props.dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY;
        props.rcDestination = { 0, 0, width, height };
        props.opacity = 255;
        props.fVisible = TRUE;
        winrt::check_hresult(DwmUpdateThumbnailProperties(probe->thumbnail, &props));
    }
    *stage = 3;
    static comp::Compositor compositor;
    auto desktop = compositor.as<native::ICompositorDesktopInterop>();
    winrt::check_hresult(desktop->CreateDesktopWindowTarget(host, TRUE,
        reinterpret_cast<native::IDesktopWindowTarget**>(winrt::put_abi(probe->target))));
    *stage = 4;
    auto factory = compositor.CreateEffectFactory(winrt::make<Lift>());
    auto brush = factory.CreateBrush();
    *stage = 5;
    if (mode >= 2)
        brush.SetSourceParameter(L"source", compositor.CreateColorBrush(winrt::Windows::UI::Color{255,64,64,64}));
    else
        brush.SetSourceParameter(L"source", mode == 1 ? compositor.CreateHostBackdropBrush() : compositor.CreateBackdropBrush());
    auto sprite = compositor.CreateSpriteVisual();
    sprite.Size({static_cast<float>(width), static_cast<float>(height)});
    sprite.Brush(brush);
    probe->target.Root(sprite);
    *result = probe.release();
    return S_OK;
}
catch (...) { return winrt::to_hresult(); }

extern "C" __declspec(dllexport) void DetachBrush(Probe* probe) noexcept { delete probe; }
