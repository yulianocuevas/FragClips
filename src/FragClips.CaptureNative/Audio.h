#pragma once
#include "Common.h"
#include <audioclient.h>
#include <mmdeviceapi.h>
#include <string>
#include <vector>

namespace fragclips {
struct AudioStats {
    uint64_t packets = 0, capturedFrames = 0, nonzeroSamples = 0;
    uint64_t discontinuities = 0, timestampErrors = 0, uncoveredFrames = 0;
    uint64_t latePacketFrames = 0, reconnects = 0;
    int64_t firstPacketQpc100ns = 0;
};
class AudioRecorder {
public:
    AudioRecorder(const std::wstring& mode, DWORD targetProcess, const std::wstring& endpointId = L"");
    void Record(int seconds, int64_t origin, const std::filesystem::path& path, std::stop_token stop);
    void RecordSegments(int seconds, int64_t origin, const std::filesystem::path& directory, std::stop_token stop);
    const AudioStats& Stats() const { return stats_; }
    bool Connected() const { return connected_.load(); }
private:
    void InitializeClient();
    bool TryReconnect(std::stop_token stop);

    std::wstring mode_;
    std::wstring endpointId_;
    std::atomic<bool> connected_{true};
    DWORD targetProcess_ = 0;
    winrt::com_ptr<IAudioClient> client_;
    winrt::com_ptr<IAudioCaptureClient> capture_;
    WAVEFORMATEX format_{};
    AudioStats stats_{};
};
class FixtureAudioRenderer {
public:
    FixtureAudioRenderer();
    void Render(int seconds, int64_t origin, std::stop_token stop);
private:
    winrt::com_ptr<IAudioClient> client_;
    winrt::com_ptr<IAudioRenderClient> render_;
    UINT32 bufferFrames_ = 0;
};
}
