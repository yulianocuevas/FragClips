#include "Audio.h"
#include <audioclientactivationparams.h>
#include <winrt/Windows.Foundation.h>
#include <algorithm>
#include <cmath>
#include <iomanip>
#include <map>
#include <sstream>

namespace fragclips {
using winrt::check_hresult;
using winrt::com_ptr;

struct ActivationHandler : winrt::implements<ActivationHandler, IActivateAudioInterfaceCompletionHandler> {
    winrt::handle done{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    HRESULT result = E_PENDING;
    com_ptr<IAudioClient> client;
    HRESULT __stdcall ActivateCompleted(IActivateAudioInterfaceAsyncOperation* operation) noexcept override {
        try {
            HRESULT activationResult{};
            com_ptr<IUnknown> activated;
            check_hresult(operation->GetActivateResult(&activationResult, activated.put()));
            check_hresult(activationResult);
            client = activated.as<IAudioClient>();
            result = S_OK;
        } catch (...) { result = winrt::to_hresult(); }
        SetEvent(done.get());
        return S_OK;
    }
};

AudioRecorder::AudioRecorder(const std::wstring& mode, DWORD targetProcess, const std::wstring& endpointId)
    : mode_(mode), endpointId_(endpointId), targetProcess_(targetProcess) {
    InitializeClient();
}

void AudioRecorder::InitializeClient() {
    capture_ = nullptr;
    client_ = nullptr;
    if (mode_ == L"process") {
        auto handler = winrt::make_self<ActivationHandler>();
        if (!handler->done) winrt::throw_last_error();
        AUDIOCLIENT_ACTIVATION_PARAMS parameters{};
        parameters.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
        parameters.ProcessLoopbackParams.TargetProcessId = targetProcess_;
        parameters.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
        PROPVARIANT variant{};
        variant.vt = VT_BLOB;
        variant.blob.cbSize = sizeof(parameters);
        variant.blob.pBlobData = reinterpret_cast<BYTE*>(&parameters);
        com_ptr<IActivateAudioInterfaceAsyncOperation> operation;
        check_hresult(ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
            __uuidof(IAudioClient), &variant, handler.get(), operation.put()));
        if (WaitForSingleObject(handler->done.get(), 8000) != WAIT_OBJECT_0)
            throw std::runtime_error("Audio process activation timed out.");
        check_hresult(handler->result);
        client_ = handler->client;
    } else {
        const auto enumerator = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
        com_ptr<IMMDevice> endpoint;
        if (endpointId_.empty()) {
            check_hresult(enumerator->GetDefaultAudioEndpoint(mode_ == L"microphone" ? eCapture : eRender,
                mode_ == L"microphone" ? eCommunications : eConsole, endpoint.put()));
            LPWSTR id = nullptr;
            check_hresult(endpoint->GetId(&id));
            endpointId_ = id;
            CoTaskMemFree(id);
        } else check_hresult(enumerator->GetDevice(endpointId_.c_str(), endpoint.put()));
        check_hresult(endpoint->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, client_.put_void()));
    }
    format_.wFormatTag = WAVE_FORMAT_PCM;
    format_.nChannels = 2;
    format_.nSamplesPerSec = 48000;
    format_.wBitsPerSample = 16;
    format_.nBlockAlign = 4;
    format_.nAvgBytesPerSec = 192000;
    DWORD flags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
    if (mode_ != L"microphone") flags |= AUDCLNT_STREAMFLAGS_LOOPBACK;
    check_hresult(client_->Initialize(AUDCLNT_SHAREMODE_SHARED, flags, 0, 0, &format_, nullptr));
    check_hresult(client_->GetService(__uuidof(IAudioCaptureClient), capture_.put_void()));
}

bool AudioRecorder::TryReconnect(std::stop_token stop) {
    // Reopen exactly the selected endpoint. Never follow a newly selected default microphone.
    connected_.store(false);
    for (int attempt = 0; attempt < 1 && !stop.stop_requested(); attempt++) {
        try {
            InitializeClient();
            check_hresult(client_->Start());
            stats_.reconnects++;
            stats_.discontinuities++;
            connected_.store(true);
            return true;
        } catch (...) {
            capture_ = nullptr;
            client_ = nullptr;
        }
    }
    return false;
}

static void WriteWave(const std::filesystem::path& path, const WAVEFORMATEX& format, const std::vector<int16_t>& samples) {
    const uint32_t dataBytes = static_cast<uint32_t>(samples.size() * sizeof(int16_t));
    const uint32_t header[] = {0x46464952, 36 + dataBytes, 0x45564157, 0x20746d66, 16};
    const uint32_t dataHeader[] = {0x61746164, dataBytes};
    auto provisional = path;
    provisional += L".writing";
    std::ofstream file(provisional, std::ios::binary | std::ios::trunc);
    file.write(reinterpret_cast<const char*>(header), sizeof(header));
    file.write(reinterpret_cast<const char*>(&format), 16);
    file.write(reinterpret_cast<const char*>(dataHeader), sizeof(dataHeader));
    file.write(reinterpret_cast<const char*>(samples.data()), dataBytes);
    file.flush();
    file.close();
    if (!file) {
        std::error_code ignored;
        std::filesystem::remove(provisional, ignored);
        throw std::runtime_error("Cannot finalize diagnostic audio file.");
    }
    AtomicReplaceFile(provisional, path);
}

static int64_t SmoothStartFrame(int64_t qpcFrame, DWORD flags, bool& hasCursor, int64_t& nextExpectedFrame) {
    constexpr int64_t maxJitterSamples = 4; // ~83 us jitter absorption to avoid 1-sample clicks/overlaps
    const bool discontinuous = (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0;
    if (!hasCursor || discontinuous || std::llabs(qpcFrame - nextExpectedFrame) > maxJitterSamples) {
        hasCursor = true;
        return qpcFrame;
    }
    return nextExpectedFrame;
}

void AudioRecorder::Record(int seconds, int64_t origin, const std::filesystem::path& path, std::stop_token stop) {
    const auto targetFrames = static_cast<size_t>(seconds) * format_.nSamplesPerSec;
    std::vector<int16_t> samples(targetFrames * 2, 0);
    std::vector<uint8_t> covered(targetFrames, 0);
    bool hasCursor = false;
    int64_t nextExpectedFrame = 0;
    check_hresult(client_->Start());
    try {
        while (!stop.stop_requested() && Qpc100ns() < origin + static_cast<int64_t>(seconds) * 10'000'000 + 2'000'000) {
            UINT32 next{};
            check_hresult(capture_->GetNextPacketSize(&next));
            if (!next) { std::this_thread::sleep_for(std::chrono::milliseconds(2)); continue; }
            BYTE* bytes{};
            UINT32 frames{};
            DWORD flags{};
            UINT64 devicePosition{}, qpc{};
            const HRESULT hr = capture_->GetBuffer(&bytes, &frames, &flags, &devicePosition, &qpc);
            if (hr == AUDCLNT_S_BUFFER_EMPTY) {
                std::this_thread::sleep_for(std::chrono::milliseconds(2));
                continue;
            }
            check_hresult(hr);
            try {
                if (frames > 0) {
                    stats_.packets++;
                    if (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) stats_.discontinuities++;
                    if (flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) {
                        stats_.timestampErrors++;
                        hasCursor = false;
                    } else {
                        if (!stats_.firstPacketQpc100ns) stats_.firstPacketQpc100ns = static_cast<int64_t>(qpc);
                        const auto qpcFrame = static_cast<int64_t>(std::llround(
                            (static_cast<int64_t>(qpc) - origin) * (48000.0 / 10'000'000.0)));
                        const auto startFrame = SmoothStartFrame(qpcFrame, flags, hasCursor, nextExpectedFrame);
                        nextExpectedFrame = startFrame + frames;
                        const auto source = reinterpret_cast<const int16_t*>(bytes);
                        for (UINT32 i = 0; i < frames; i++) {
                            const auto destination = startFrame + i;
                            if (destination < 0 || destination >= static_cast<int64_t>(targetFrames)) continue;
                            const auto frameIndex = static_cast<size_t>(destination);
                            if (!covered[frameIndex]) {
                                covered[frameIndex] = 1;
                                stats_.capturedFrames++;
                            }
                            for (size_t channel = 0; channel < 2; channel++) {
                                const auto value = (flags & AUDCLNT_BUFFERFLAGS_SILENT) ? int16_t{0} : source[i * 2 + channel];
                                samples[frameIndex * 2 + channel] = value;
                                if (value != 0) stats_.nonzeroSamples++;
                            }
                        }
                    }
                }
            } catch (...) { capture_->ReleaseBuffer(frames); throw; }
            check_hresult(capture_->ReleaseBuffer(frames));
        }
    } catch (...) { client_->Stop(); throw; }
    check_hresult(client_->Stop());
    stats_.uncoveredFrames = static_cast<uint64_t>(std::count(covered.begin(), covered.end(), uint8_t{0}));
    // Uncovered intervals are explicitly silent and counted, not presented as captured sound.
    WriteWave(path, format_, samples);
}

static constexpr int64_t chunkFrames = 96000; // two seconds; bounded independently of session duration
void AudioRecorder::RecordSegments(int seconds, int64_t origin, const std::filesystem::path& directory, std::stop_token stop) {
    struct Chunk {
        std::vector<int16_t> samples = std::vector<int16_t>(chunkFrames * 2, 0);
        std::vector<uint8_t> covered = std::vector<uint8_t>(chunkFrames, 0);
    };
    std::map<int64_t, Chunk> chunks;
    const int64_t totalFrames = static_cast<int64_t>(seconds) * 48000;
    int64_t nextChunk = 0;
    bool hasCursor = false;
    int64_t nextExpectedFrame = 0;
    bool deviceAlive = true;
    int64_t reconnectAt = 0;

    check_hresult(client_->Start());
    try {
        while (!stop.stop_requested() && nextChunk * chunkFrames < totalFrames) {
            if (!deviceAlive && Qpc100ns() >= reconnectAt) {
                deviceAlive = TryReconnect(stop);
                reconnectAt = Qpc100ns() + 5'000'000;
            }
            UINT32 next = 0;
            if (deviceAlive) {
                const HRESULT hrNext = capture_->GetNextPacketSize(&next);
                if (hrNext == AUDCLNT_E_DEVICE_INVALIDATED || hrNext == AUDCLNT_E_SERVICE_NOT_RUNNING) {
                    hasCursor = false;
                    deviceAlive = TryReconnect(stop);
                    next = 0;
                } else {
                    check_hresult(hrNext);
                }
            }

            if (deviceAlive && next) {
                BYTE* bytes{};
                UINT32 frames{};
                DWORD flags{};
                UINT64 position{}, qpc{};
                const HRESULT hrBuf = capture_->GetBuffer(&bytes, &frames, &flags, &position, &qpc);
                if (hrBuf == AUDCLNT_E_DEVICE_INVALIDATED || hrBuf == AUDCLNT_E_SERVICE_NOT_RUNNING) {
                    hasCursor = false;
                    deviceAlive = TryReconnect(stop);
                } else if (hrBuf != AUDCLNT_S_BUFFER_EMPTY) {
                    check_hresult(hrBuf);
                    try {
                        if (frames > 0) {
                            stats_.packets++;
                            if (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) stats_.discontinuities++;
                            if (flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) {
                                stats_.timestampErrors++;
                                hasCursor = false;
                            } else {
                                if (!stats_.firstPacketQpc100ns) stats_.firstPacketQpc100ns = static_cast<int64_t>(qpc);
                                const auto qpcFrame = static_cast<int64_t>(std::llround((static_cast<int64_t>(qpc) - origin) * 0.0048));
                                const auto first = SmoothStartFrame(qpcFrame, flags, hasCursor, nextExpectedFrame);
                                nextExpectedFrame = first + frames;
                                const auto source = reinterpret_cast<const int16_t*>(bytes);
                                for (UINT32 i = 0; i < frames; i++) {
                                    const auto absolute = first + i;
                                    if (absolute < 0 || absolute >= totalFrames) continue;
                                    const auto index = absolute / chunkFrames;
                                    if (index < nextChunk) { stats_.latePacketFrames++; continue; }
                                    if (index > nextChunk + 2) { stats_.timestampErrors++; continue; }
                                    auto& chunk = chunks[index];
                                    const auto offset = static_cast<size_t>(absolute % chunkFrames);
                                    if (!chunk.covered[offset]) {
                                        chunk.covered[offset] = 1;
                                        stats_.capturedFrames++;
                                    }
                                    for (size_t channel = 0; channel < 2; channel++) {
                                        const auto value = (flags & AUDCLNT_BUFFERFLAGS_SILENT) ? int16_t{0} : source[i * 2 + channel];
                                        chunk.samples[offset * 2 + channel] = value;
                                        if (value) stats_.nonzeroSamples++;
                                    }
                                }
                            }
                        }
                    } catch (...) { capture_->ReleaseBuffer(frames); throw; }
                    check_hresult(capture_->ReleaseBuffer(frames));
                }
            }

            // Drain all overdue chunks so temporary pauses never stall chunk emission behind video.
            while (!stop.stop_requested() && nextChunk * chunkFrames < totalFrames) {
                const auto endFrame = std::min((nextChunk + 1) * chunkFrames, totalFrames);
                const auto deadline = origin + endFrame * 10'000'000 / 48000 + 2'000'000; // 200 ms bounded drain grace
                if (Qpc100ns() < deadline) break;
                auto& chunk = chunks[nextChunk];
                const auto validFrames = static_cast<size_t>(endFrame - nextChunk * chunkFrames);
                stats_.uncoveredFrames += static_cast<uint64_t>(std::count(chunk.covered.begin(), chunk.covered.begin() + validFrames, uint8_t{0}));
                chunk.samples.resize(validFrames * 2);
                std::wostringstream filename;
                filename << L"audio-" << std::setw(6) << std::setfill(L'0') << nextChunk << L".wav";
                WriteWave(directory / filename.str(), format_, chunk.samples);
                chunks.erase(nextChunk++);
            }
            if (!next || !deviceAlive) std::this_thread::sleep_for(std::chrono::milliseconds(2));
        }
    } catch (...) {
        if (client_) client_->Stop();
        throw;
    }
    if (client_) check_hresult(client_->Stop());
}

FixtureAudioRenderer::FixtureAudioRenderer() {
    const auto enumerator = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
    com_ptr<IMMDevice> endpoint;
    check_hresult(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, endpoint.put()));
    check_hresult(endpoint->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, client_.put_void()));
    WAVEFORMATEX format{WAVE_FORMAT_IEEE_FLOAT, 2, 48000, 384000, 8, 32, 0};
    check_hresult(client_->Initialize(AUDCLNT_SHAREMODE_SHARED,
        AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 0, 0, &format, nullptr));
    check_hresult(client_->GetBufferSize(&bufferFrames_));
    check_hresult(client_->GetService(__uuidof(IAudioRenderClient), render_.put_void()));
}

void FixtureAudioRenderer::Render(int seconds, int64_t origin, std::stop_token stop) {
    // Timeline follows submitted sample positions. Endpoint latency is measured by the A/V check, not assumed zero.
    const auto startOffset = (Qpc100ns() - origin) / 10'000'000.0;
    uint64_t written = 0;
    check_hresult(client_->Start());
    try {
        while (!stop.stop_requested() && Qpc100ns() < origin + static_cast<int64_t>(seconds) * 10'000'000) {
            UINT32 padding{};
            check_hresult(client_->GetCurrentPadding(&padding));
            const auto available = bufferFrames_ - padding;
            if (available) {
                BYTE* data{};
                check_hresult(render_->GetBuffer(available, &data));
                auto floats = reinterpret_cast<float*>(data);
                for (UINT32 i = 0; i < available; i++) {
                    const auto t = startOffset + (written + i) / 48000.0;
                    const auto phase = t - std::floor(t);
                    const auto value = phase >= 0.5 && phase < 0.6
                        ? static_cast<float>(0.025 * std::sin(t * 2 * 3.141592653589793 * 660)) : 0.0f;
                    floats[i * 2] = floats[i * 2 + 1] = value;
                }
                check_hresult(render_->ReleaseBuffer(available, 0));
                written += available;
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(2));
        }
    } catch (...) { client_->Stop(); throw; }
    check_hresult(client_->Stop());
}
}
