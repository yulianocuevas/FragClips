#pragma once
#include "Common.h"
#include <d3d11.h>
#include <dxgi.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <condition_variable>
#include <mutex>
#include <utility>
#include <vector>

namespace fragclips {
class CaptureSource {
public:
    explicit CaptureSource(HWND window, bool nv12 = false, int fps = 60, uint64_t adapterLuid = 0);
    ~CaptureSource();
    CaptureSource(const CaptureSource&) = delete;
    CaptureSource& operator=(const CaptureSource&) = delete;
    bool ReadLatest(std::vector<uint8_t>& pixels, int64_t& timestamp, uint64_t& sequence);
    int Width() const { return nv12_ ? width_ / 2 * 2 : width_; }
    int Height() const { return nv12_ ? height_ / 2 * 2 : height_; }
    uint64_t Received() const { return state_->received.load(); }
    uint64_t Resizes() const { return resizes_; }
    bool Closed() const { return state_->closed.load(); }
    bool Failed() const { return state_->failed.load(); }
private:
    struct FrameState {
        winrt::Windows::Graphics::Capture::Direct3D11CaptureFrame latest{nullptr};
        std::mutex mutex;
        std::condition_variable frameReady;
        std::atomic<bool> closed{false};
        std::atomic<bool> failed{false};
        std::atomic<uint64_t> received{0};
        uint64_t sequence = 0;
    };
    struct ScopedMap {
        ID3D11DeviceContext* context = nullptr;
        ID3D11Resource* resource = nullptr;
        ~ScopedMap() { if (context && resource) context->Unmap(resource, 0); }
    };
    void Close() noexcept;
    void ConfigureVideoProcessorRects(int sourceWidth, int sourceHeight);
    ID3D11VideoProcessorInputView* GetOrCreateInputView(ID3D11Texture2D* texture);

    std::shared_ptr<FrameState> state_ = std::make_shared<FrameState>();
    winrt::com_ptr<ID3D11Device> device_;
    winrt::com_ptr<ID3D11DeviceContext> context_;
    winrt::com_ptr<ID3D11Texture2D> staging_;
    D3D11_TEXTURE2D_DESC stagingDesc_{};
    winrt::com_ptr<ID3D11VideoDevice> videoDevice_;
    winrt::com_ptr<ID3D11VideoContext> videoContext_;
    winrt::com_ptr<ID3D11VideoProcessorEnumerator> enumerator_;
    winrt::com_ptr<ID3D11VideoProcessor> processor_;
    winrt::com_ptr<ID3D11Texture2D> nv12Texture_;
    winrt::com_ptr<ID3D11VideoProcessorOutputView> outputView_;
    std::vector<std::pair<ID3D11Texture2D*, winrt::com_ptr<ID3D11VideoProcessorInputView>>> inputViews_;
    bool nv12_ = false;
    winrt::Windows::Graphics::DirectX::Direct3D11::IDirect3DDevice directDevice_{nullptr};
    winrt::Windows::Graphics::Capture::GraphicsCaptureItem item_{nullptr};
    winrt::Windows::Graphics::Capture::Direct3D11CaptureFramePool pool_{nullptr};
    winrt::Windows::Graphics::Capture::GraphicsCaptureSession session_{nullptr};
    winrt::event_token frameToken_{}, closedToken_{};
    int width_ = 0, height_ = 0;
    int poolWidth_ = 0, poolHeight_ = 0;
    uint64_t resizes_ = 0;
};
}
