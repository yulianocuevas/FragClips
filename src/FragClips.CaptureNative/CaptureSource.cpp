#include "CaptureSource.h"
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <algorithm>
#include <cstring>

using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

namespace fragclips {
static com_ptr<IDXGIAdapter1> FindAdapterByLuid(uint64_t adapterLuid) {
    if (adapterLuid == 0) return nullptr;
    com_ptr<IDXGIFactory1> factory;
    if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory1), factory.put_void()))) return nullptr;
    const auto targetLow = static_cast<DWORD>(adapterLuid & 0xFFFFFFFFULL);
    const auto targetHigh = static_cast<LONG>((adapterLuid >> 32) & 0xFFFFFFFFULL);
    for (UINT index = 0;; index++) {
        com_ptr<IDXGIAdapter1> adapter;
        if (factory->EnumAdapters1(index, adapter.put()) == DXGI_ERROR_NOT_FOUND) break;
        DXGI_ADAPTER_DESC1 desc{};
        if (SUCCEEDED(adapter->GetDesc1(&desc)) &&
            desc.AdapterLuid.LowPart == targetLow && desc.AdapterLuid.HighPart == targetHigh)
            return adapter;
    }
    return nullptr;
}

CaptureSource::CaptureSource(HWND window, bool nv12, int fps, uint64_t adapterLuid) : nv12_(nv12) {
    if (!IsWindow(window)) throw std::runtime_error("The selected window no longer exists.");
    if (!GraphicsCaptureSession::IsSupported()) throw std::runtime_error("Windows Graphics Capture is not supported.");
    auto interop = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
    check_hresult(interop->CreateForWindow(window, guid_of<GraphicsCaptureItem>(), put_abi(item_)));
    auto size = item_.Size();
    for (int wait = 0; wait < 25 && (size.Width < 2 || size.Height < 2); wait++) {
        std::this_thread::sleep_for(std::chrono::milliseconds(20));
        size = item_.Size();
    }
    width_ = poolWidth_ = size.Width;
    height_ = poolHeight_ = size.Height;
    if (width_ < 2 || height_ < 2 || width_ > 3840 || height_ > 2160)
        throw std::runtime_error("Capture size (" + std::to_string(width_) + "x" + std::to_string(height_) + ") outside the validated diagnostic limit (up to 3840x2160).");

    const auto adapter = FindAdapterByLuid(adapterLuid);
    const UINT createFlags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | (nv12_ ? D3D11_CREATE_DEVICE_VIDEO_SUPPORT : 0);
    D3D_FEATURE_LEVEL level{};
    HRESULT hr = D3D11CreateDevice(
        adapter.get(),
        adapter ? D3D_DRIVER_TYPE_UNKNOWN : D3D_DRIVER_TYPE_HARDWARE,
        nullptr, createFlags, nullptr, 0, D3D11_SDK_VERSION, device_.put(), &level, context_.put());
    if (FAILED(hr) && adapter) {
        // Explicit fallback to default hardware adapter if the hinted adapter lacks video support.
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, createFlags,
            nullptr, 0, D3D11_SDK_VERSION, device_.put(), &level, context_.put()));
    } else {
        check_hresult(hr);
    }

    if (nv12_) {
        videoDevice_ = device_.as<ID3D11VideoDevice>();
        videoContext_ = context_.as<ID3D11VideoContext>();
        const UINT rate = static_cast<UINT>(std::max(fps, 1));
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC content{};
        content.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        content.InputWidth = width_;
        content.InputHeight = height_;
        content.OutputWidth = Width();
        content.OutputHeight = Height();
        content.InputFrameRate = {rate, 1};
        content.OutputFrameRate = {rate, 1};
        content.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
        check_hresult(videoDevice_->CreateVideoProcessorEnumerator(&content, enumerator_.put()));
        UINT support{};
        check_hresult(enumerator_->CheckVideoProcessorFormat(DXGI_FORMAT_NV12, &support));
        if (!(support & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT))
            throw std::runtime_error("Adapter cannot convert capture to NV12.");
        check_hresult(videoDevice_->CreateVideoProcessor(enumerator_.get(), 0, processor_.put()));

        D3D11_TEXTURE2D_DESC target{};
        target.Width = Width();
        target.Height = Height();
        target.MipLevels = 1;
        target.ArraySize = 1;
        target.Format = DXGI_FORMAT_NV12;
        target.SampleDesc.Count = 1;
        target.Usage = D3D11_USAGE_DEFAULT;
        target.BindFlags = D3D11_BIND_RENDER_TARGET;
        check_hresult(device_->CreateTexture2D(&target, nullptr, nv12Texture_.put()));

        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC output{};
        output.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        check_hresult(videoDevice_->CreateVideoProcessorOutputView(nv12Texture_.get(), enumerator_.get(), &output, outputView_.put()));

        target.Usage = D3D11_USAGE_STAGING;
        target.BindFlags = 0;
        target.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        check_hresult(device_->CreateTexture2D(&target, nullptr, staging_.put()));
        stagingDesc_ = target;

        D3D11_VIDEO_COLOR black{};
        black.YCbCr = {0.0625f, 0.5f, 0.5f, 1.0f};
        videoContext_->VideoProcessorSetOutputBackgroundColor(processor_.get(), TRUE, &black);
        ConfigureVideoProcessorRects(Width(), Height());

        D3D11_VIDEO_PROCESSOR_COLOR_SPACE inputColor{};
        inputColor.YCbCr_Matrix = 1;
        inputColor.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE outputColor{};
        outputColor.YCbCr_Matrix = 1;
        outputColor.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;
        videoContext_->VideoProcessorSetStreamColorSpace(processor_.get(), 0, &inputColor);
        videoContext_->VideoProcessorSetOutputColorSpace(processor_.get(), &outputColor);
        videoContext_->VideoProcessorSetStreamAutoProcessingMode(processor_.get(), 0, FALSE);
    }

    auto dxgi = device_.as<IDXGIDevice>();
    com_ptr<IInspectable> inspectable;
    check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.get(), inspectable.put()));
    directDevice_ = inspectable.as<IDirect3DDevice>();

    try {
        pool_ = Direct3D11CaptureFramePool::CreateFreeThreaded(
            directDevice_, DirectXPixelFormat::B8G8R8A8UIntNormalized, 3, size);
        const auto state = state_;
        closedToken_ = item_.Closed([state](auto&&, auto&&) {
            state->closed.store(true);
            state->frameReady.notify_all();
        });
        frameToken_ = pool_.FrameArrived([state](auto&& sender, auto&&) {
            try {
                auto frame = sender.TryGetNextFrame();
                if (!frame) return;
                std::lock_guard lock(state->mutex);
                if (state->closed.load()) return;
                state->latest = std::move(frame); // one pending frame; callback never performs readback or pipe I/O
                state->sequence = ++state->received;
                state->frameReady.notify_all();
            } catch (...) {
                state->failed.store(true);
                state->closed.store(true);
                state->frameReady.notify_all();
            }
        });
        session_ = pool_.CreateCaptureSession(item_);
        try {
            // Remove the distracting yellow WGC capture border on Windows 11 (22000+) / Win10 21H1+ when supported.
            if (winrt::Windows::Foundation::Metadata::ApiInformation::IsPropertyPresent(
                    L"Windows.Graphics.Capture.GraphicsCaptureSession", L"IsBorderRequired")) {
                session_.IsBorderRequired(false);
            }
        } catch (...) {
            // Gracefully fall back on older Windows builds or policy-restricted sessions.
        }
        session_.StartCapture();
        std::unique_lock lock(state_->mutex);
        if (!state_->frameReady.wait_for(lock, std::chrono::seconds(8),
                [state] { return state->latest || state->closed.load(); }) || !state_->latest)
            throw std::runtime_error("No capture frames arrived from the selected window.");
    } catch (...) {
        Close();
        throw;
    }
}

CaptureSource::~CaptureSource() { Close(); }

void CaptureSource::Close() noexcept {
    // Callbacks own independent state, never a raw pointer into a destroyed source.
    {
        std::lock_guard lock(state_->mutex);
        state_->closed.store(true);
        state_->latest = nullptr;
    }
    state_->frameReady.notify_all();
    try { if (session_) session_.Close(); } catch (...) {}
    try { if (pool_ && frameToken_.value) pool_.FrameArrived(frameToken_); } catch (...) {}
    try { if (pool_) pool_.Close(); } catch (...) {}
    try { if (item_ && closedToken_.value) item_.Closed(closedToken_); } catch (...) {}
    inputViews_.clear();
}

void CaptureSource::ConfigureVideoProcessorRects(int sourceWidth, int sourceHeight) {
    const int outW = Width();
    const int outH = Height();
    const RECT srcRect{0, 0, sourceWidth, sourceHeight};
    const RECT targetRect{0, 0, outW, outH};
    RECT destRect = targetRect;
    if (sourceWidth != outW || sourceHeight != outH) {
        const double scale = std::min(static_cast<double>(outW) / sourceWidth, static_cast<double>(outH) / sourceHeight);
        const int scaledW = std::max(2, static_cast<int>(sourceWidth * scale) / 2 * 2);
        const int scaledH = std::max(2, static_cast<int>(sourceHeight * scale) / 2 * 2);
        const int left = (outW - scaledW) / 2;
        const int top = (outH - scaledH) / 2;
        destRect = RECT{left, top, left + scaledW, top + scaledH};
    }
    videoContext_->VideoProcessorSetStreamSourceRect(processor_.get(), 0, TRUE, &srcRect);
    videoContext_->VideoProcessorSetStreamDestRect(processor_.get(), 0, TRUE, &destRect);
    videoContext_->VideoProcessorSetOutputTargetRect(processor_.get(), TRUE, &targetRect);
}

ID3D11VideoProcessorInputView* CaptureSource::GetOrCreateInputView(ID3D11Texture2D* texture) {
    for (const auto& entry : inputViews_) {
        if (entry.first == texture) return entry.second.get();
    }
    if (inputViews_.size() >= 6) inputViews_.clear();
    D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC input{};
    input.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
    com_ptr<ID3D11VideoProcessorInputView> view;
    check_hresult(videoDevice_->CreateVideoProcessorInputView(texture, enumerator_.get(), &input, view.put()));
    auto* raw = view.get();
    inputViews_.emplace_back(texture, std::move(view));
    return raw;
}

bool CaptureSource::ReadLatest(std::vector<uint8_t>& pixels, int64_t& timestamp, uint64_t& sequence) {
    if (state_->closed.load()) throw std::runtime_error("The selected source closed or capture failed.");
    Direct3D11CaptureFrame frame{nullptr};
    {
        std::lock_guard lock(state_->mutex);
        frame = state_->latest;
        if (sequence == state_->sequence) return false;
        sequence = state_->sequence;
    }
    if (!frame) return false;

    const auto size = frame.ContentSize();
    if (size.Width < 2 || size.Height < 2) return false;
    if (size.Width != poolWidth_ || size.Height != poolHeight_) {
        if (!nv12_)
            throw std::runtime_error("Capture source resized. Stop this epoch instead of mixing incompatible frames.");
        if (size.Width > 3840 || size.Height > 2160) return false;
        poolWidth_ = size.Width;
        poolHeight_ = size.Height;
        resizes_++;
        inputViews_.clear();
        pool_.Recreate(directDevice_, DirectXPixelFormat::B8G8R8A8UIntNormalized, 3, size);
        ConfigureVideoProcessorRects(poolWidth_, poolHeight_);
        return false; // Wait for cleanly sized frame from recreated pool.
    }

    auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
    com_ptr<ID3D11Texture2D> texture;
    check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D), texture.put_void()));
    D3D11_TEXTURE2D_DESC texDesc{};
    texture->GetDesc(&texDesc);

    if (!staging_) {
        stagingDesc_ = texDesc;
        stagingDesc_.Usage = D3D11_USAGE_STAGING;
        stagingDesc_.BindFlags = 0;
        stagingDesc_.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        stagingDesc_.MiscFlags = 0;
        check_hresult(device_->CreateTexture2D(&stagingDesc_, nullptr, staging_.put()));
    }

    if (nv12_) {
        const int srcW = std::min(poolWidth_, static_cast<int>(texDesc.Width));
        const int srcH = std::min(poolHeight_, static_cast<int>(texDesc.Height));
        if (srcW < 2 || srcH < 2) return false;
        auto* inputView = GetOrCreateInputView(texture.get());
        D3D11_VIDEO_PROCESSOR_STREAM stream{};
        stream.Enable = TRUE;
        stream.pInputSurface = inputView;
        check_hresult(videoContext_->VideoProcessorBlt(processor_.get(), outputView_.get(), 0, 1, &stream));
        context_->CopyResource(staging_.get(), nv12Texture_.get());
    } else {
        if (texDesc.Width != stagingDesc_.Width || texDesc.Height != stagingDesc_.Height || texDesc.Format != stagingDesc_.Format)
            throw std::runtime_error("Capture texture format or size diverged from diagnostic staging texture.");
        context_->CopyResource(staging_.get(), texture.get());
    }

    const size_t rowBytes = static_cast<size_t>(Width()) * (nv12_ ? 1 : 4);
    const int rows = Height() * (nv12_ ? 3 : 2) / 2;
    pixels.resize(rowBytes * static_cast<size_t>(rows));

    D3D11_MAPPED_SUBRESOURCE mapped{};
    check_hresult(context_->Map(staging_.get(), 0, D3D11_MAP_READ, 0, &mapped));
    ScopedMap guard{context_.get(), staging_.get()};
    if (mapped.RowPitch < rowBytes)
        throw std::runtime_error("Mapped D3D11 staging RowPitch smaller than expected scanline size.");

    const auto* src = static_cast<const uint8_t*>(mapped.pData);
    auto* dst = pixels.data();
    if (mapped.RowPitch == rowBytes) {
        std::memcpy(dst, src, rowBytes * static_cast<size_t>(rows));
    } else {
        for (int row = 0; row < rows; row++)
            std::memcpy(dst + static_cast<size_t>(row) * rowBytes, src + static_cast<size_t>(row) * mapped.RowPitch, rowBytes);
    }

    timestamp = frame.SystemRelativeTime().count();
    return true;
}
}
