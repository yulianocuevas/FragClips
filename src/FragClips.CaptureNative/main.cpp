#include "Audio.h"
#include "CaptureSource.h"
#include "Fixture.h"
#include "VideoPipe.h"
#include <algorithm>
#include <fcntl.h>
#include <iomanip>
#include <io.h>
#include <iostream>
#include <map>
#include <sstream>
#include <timeapi.h>
#include <functiondiscoverykeys_devpkey.h>

using namespace fragclips;
using namespace winrt;
using namespace winrt::Windows::Data::Json;

static void WriteAudioJson(std::ostringstream& out, const char* key, const AudioStats& stats) {
    out << ",\"" << key << "\":{"
        << "\"packets\":" << stats.packets
        << ",\"capturedFrames\":" << stats.capturedFrames
        << ",\"nonzeroSamples\":" << stats.nonzeroSamples
        << ",\"uncoveredFrames\":" << stats.uncoveredFrames
        << ",\"discontinuities\":" << stats.discontinuities
        << ",\"timestampErrors\":" << stats.timestampErrors
        << ",\"latePacketFrames\":" << stats.latePacketFrames
        << ",\"reconnects\":" << stats.reconnects
        << ",\"firstPacketQpc100ns\":" << stats.firstPacketQpc100ns
        << "}";
}

static void Capture(HWND window, const std::map<std::wstring, std::wstring>& options, bool fixture) {
    Apartment apartment;
    const auto seconds = ParseStrictInt(options.at(L"--seconds"), "--seconds");
    const auto fps = ParseStrictInt(options.at(L"--fps"), "--fps");
    const auto mode = options.at(L"--audio");
    const auto microphone = options.at(L"--microphone") == L"true";
    const auto replay = options.contains(L"--replay") && options.at(L"--replay") == L"true";
    if (seconds < 1 || seconds > (replay ? 86400 : 30)
        || (fps != 15 && fps != 30 && fps != 60 && fps != 120)
        || (fps == 120 && (fixture || !replay)))
        throw std::runtime_error("Diagnostic duration or FPS outside bounds.");
    if (replay && (!options.contains(L"--session-start") || !options.contains(L"--progress-file")))
        throw std::runtime_error("Replay requires start/progress metadata paths.");
    if (mode != L"none" && mode != L"process" && mode != L"system") throw std::runtime_error("Invalid audio mode.");
    if (options.at(L"--microphone") != L"true" && options.at(L"--microphone") != L"false")
        throw std::runtime_error("Explicit microphone true/false is required.");
    if (fixture && (mode == L"system" || microphone))
        throw std::runtime_error("Fixture only captures its own process audio, never system or microphone.");

    DWORD process{};
    GetWindowThreadProcessId(window, &process);
    if (!process) throw std::runtime_error("The source process is unavailable.");
    if (options.contains(L"--expected-process") && ParseStrictUInt32(options.at(L"--expected-process"), "--expected-process") != process)
        throw std::runtime_error("The detected window now belongs to another process; capture refused.");

    const uint64_t adapterLuid = options.contains(L"--adapter-luid")
        ? ParseStrictUInt64(options.at(L"--adapter-luid"), "--adapter-luid") : 0;
    const DWORD expectedEncoderPid = options.contains(L"--expected-encoder-pid")
        ? static_cast<DWORD>(ParseStrictUInt32(options.at(L"--expected-encoder-pid"), "--expected-encoder-pid")) : 0;

    const auto nv12 = options.contains(L"--pixel-format") && options.at(L"--pixel-format") == L"nv12";
    CaptureSource source(window, nv12, fps, adapterLuid);
    std::vector<uint8_t> pixels, candidate;
    uint64_t sequence = 0;
    int64_t timestamp = 0;
    if (!source.ReadLatest(pixels, timestamp, sequence) || pixels.empty())
        throw std::runtime_error("No initial image from the selected source.");

    std::unique_ptr<VideoPipe> videoPipe;
    if (options.contains(L"--video-pipe")) videoPipe = std::make_unique<VideoPipe>(options.at(L"--video-pipe"));
    std::unique_ptr<AudioRecorder> game, mic;
    if (mode != L"none") game = std::make_unique<AudioRecorder>(mode, process,
        options.contains(L"--output-device") && mode == L"system" ? options.at(L"--output-device") : L"");
    if (microphone) mic = std::make_unique<AudioRecorder>(L"microphone", process,
        options.contains(L"--microphone-device") ? options.at(L"--microphone-device") : L"");
    std::unique_ptr<FixtureAudioRenderer> tone;
    if (fixture && game) tone = std::make_unique<FixtureAudioRenderer>(); // prepare before the session origin

    JsonObject metadata;
    Number(metadata, L"protocolVersion", 5);
    Text(metadata, L"videoTransport", videoPipe ? L"PrivateNamedPipe" : L"StdoutDiagnostic");
    Number(metadata, L"width", source.Width());
    Number(metadata, L"height", source.Height());
    Number(metadata, L"fps", fps);
    Number(metadata, L"seconds", seconds);
    Number(metadata, L"processId", process);
    std::wostringstream windowValue;
    windowValue << L"0x" << std::hex << reinterpret_cast<uintptr_t>(window);
    Text(metadata, L"windowHandle", windowValue.str());
    Text(metadata, L"pixelFormat", nv12 ? L"nv12" : L"bgra");
    Text(metadata, L"backend", L"WindowsGraphicsCapture");
    Text(metadata, L"audioMode", mode);
    metadata.Insert(L"microphone", JsonValue::CreateBooleanValue(microphone));
    SaveJson(options.at(L"--metadata"), metadata);

    std::string command;
    if (!std::getline(std::cin, command)) throw std::runtime_error("Capture start handshake was not received.");
    DWORD handshakeEncoderPid = expectedEncoderPid;
    if (command.starts_with("start ")) {
        size_t end{};
        const auto pidVal = std::stoul(command.substr(6), &end, 10);
        if (end != command.size() - 6) throw std::runtime_error("Invalid start handshake PID.");
        handshakeEncoderPid = static_cast<DWORD>(pidVal);
    } else if (command != "start") {
        throw std::runtime_error("Capture start handshake was not received.");
    }

    if (videoPipe) videoPipe->Connect(20000, handshakeEncoderPid);
    winrt::handle stopEvent;
    if (options.contains(L"--stop-event")) {
        stopEvent.attach(OpenEventW(SYNCHRONIZE, FALSE, options.at(L"--stop-event").c_str()));
        if (!stopEvent) winrt::throw_last_error();
    }
    const auto origin = Qpc100ns();
    if (replay) {
        // Exact 64-bit integer JSON avoids IEEE-754 double precision loss on long uptimes.
        std::ostringstream startJson;
        startJson << "{\"originQpc100ns\":" << origin << "}";
        SaveRawJson(options.at(L"--session-start"), startJson.str());
    }
    if (fixture) fixtureOrigin.store(origin);

    std::atomic<bool> workerFailed{false};
    std::exception_ptr audioError, micError, renderError;
    std::jthread audioWorker, micWorker, renderer;
    if (game) audioWorker = std::jthread([&](std::stop_token stop) {
        try {
            Apartment threadApartment;
            if (replay) game->RecordSegments(seconds, origin, options.at(L"--audio-file"), stop);
            else game->Record(seconds, origin, options.at(L"--audio-file"), stop);
        } catch (...) {
            audioError = std::current_exception();
            workerFailed.store(true);
        }
    });
    if (mic) micWorker = std::jthread([&](std::stop_token stop) {
        try {
            Apartment threadApartment;
            if (replay) mic->RecordSegments(seconds, origin, options.at(L"--mic-file"), stop);
            else mic->Record(seconds, origin, options.at(L"--mic-file"), stop);
        } catch (...) {
            micError = std::current_exception();
            workerFailed.store(true);
        }
    });
    if (fixture && game) renderer = std::jthread([&](std::stop_token stop) {
        try {
            Apartment threadApartment;
            tone->Render(seconds, origin, stop);
        } catch (...) {
            renderError = std::current_exception();
            workerFailed.store(true);
        }
    });

    uint64_t duplicates = 0, lateSlots = 0;
    uint64_t rejectedFutureFrames = 0, startupBlackSlots = 0;
    int64_t firstTimestamp = 0, maxWrite100ns = 0, maxRead100ns = 0;
    bool receivedPostOriginFrame = false;
    std::ofstream progress;
    if (replay) {
        progress.open(std::filesystem::path(options.at(L"--progress-file")), std::ios::binary | std::ios::trunc);
        if (!progress) throw std::runtime_error("Cannot create replay progress log.");
    }

    HighResolutionWaiter waiter;
    int targetFrames = seconds * fps, writtenFrames = 0;
    bool sourceEnded = false, stoppedEarly = false;
    for (int frame = 0; frame < targetFrames; frame++) {
        if (source.Failed()) throw std::runtime_error("Windows Graphics Capture failed; this session was preserved for recovery.");
        if (!stoppedEarly && replay && ((stopEvent && WaitForSingleObject(stopEvent.get(), 0) == WAIT_OBJECT_0) || source.Closed())) {
            sourceEnded = source.Closed();
            targetFrames = std::min(targetFrames, (frame / (fps * 2) + 1) * fps * 2);
            stoppedEarly = true;
        }
        sourceEnded = sourceEnded || source.Closed();
        if (workerFailed.load()) {
            if (audioWorker.joinable()) { audioWorker.request_stop(); audioWorker.join(); }
            if (micWorker.joinable()) { micWorker.request_stop(); micWorker.join(); }
            if (renderer.joinable()) { renderer.request_stop(); renderer.join(); }
            if (audioError) std::rethrow_exception(audioError);
            if (micError) std::rethrow_exception(micError);
            if (renderError) std::rethrow_exception(renderError);
        }
        const auto due = origin + static_cast<int64_t>(frame) * 10'000'000 / fps;
        waiter.WaitUntilQpc100ns(due);
        const auto slotEnd = due + 10'000'000 / fps;
        const auto late = Qpc100ns() > slotEnd;
        if (late) lateSlots++;
        if (source.Closed() && !replay) throw std::runtime_error("The selected source closed or capture failed.");
        const auto beforeRead = Qpc100ns();
        bool updated = false;
        int64_t candidateTimestamp = 0;
        // Backpressure must not stamp a future source frame into a missed past CFR slot.
        // Repeat the last valid image for late slots instead; count the degradation explicitly.
        if (!sourceEnded && !late && source.ReadLatest(candidate, candidateTimestamp, sequence)) {
            if (candidateTimestamp <= slotEnd) {
                pixels.swap(candidate);
                timestamp = candidateTimestamp;
                updated = true;
                receivedPostOriginFrame = true;
            } else rejectedFutureFrames++;
        }
        if (!updated) duplicates++;
        if (!receivedPostOriginFrame && timestamp == 0) startupBlackSlots++;
        maxRead100ns = std::max(maxRead100ns, Qpc100ns() - beforeRead);
        if (pixels.empty()) throw std::runtime_error("The first captured frame is unavailable.");
        if (!firstTimestamp) firstTimestamp = timestamp;
        const auto beforeWrite = Qpc100ns();
        auto remaining = pixels.size();
        const auto* current = pixels.data();
        if (videoPipe) videoPipe->Write(current, remaining, 10000);
        else while (remaining) {
            const auto chunk = static_cast<unsigned int>(std::min(remaining, static_cast<size_t>(1 << 20)));
            const auto written = _write(_fileno(stdout), current, chunk);
            if (written <= 0) throw std::runtime_error("Video output pipe closed or failed.");
            current += written;
            remaining -= static_cast<size_t>(written);
        }
        maxWrite100ns = std::max(maxWrite100ns, Qpc100ns() - beforeWrite);
        writtenFrames = frame + 1;
        if (replay && ((frame + 1) % fps == 0 || frame + 1 == targetFrames)) {
            progress << frame + 1 << ',' << Qpc100ns() << ',' << duplicates << ',' << lateSlots
                << ',' << (!game || game->Connected() ? 1 : 0) << ',' << (!mic || mic->Connected() ? 1 : 0) << '\n';
            progress.flush();
            if (!progress) throw std::runtime_error("Cannot persist replay progress.");
        }
    }

    videoPipe.reset(); // EOF closes the last video segment while audio drains its matching boundary.
    if (stoppedEarly) {
        waiter.WaitUntilQpc100ns(origin + static_cast<int64_t>(writtenFrames) * 10'000'000 / fps + 3'000'000);
        audioWorker.request_stop(); micWorker.request_stop(); renderer.request_stop();
    }
    if (audioWorker.joinable()) audioWorker.join();
    if (micWorker.joinable()) micWorker.join();
    if (renderer.joinable()) renderer.join();
    if (audioError) std::rethrow_exception(audioError);
    if (micError) std::rethrow_exception(micError);
    if (renderError) std::rethrow_exception(renderError);

    // Emit exact 64-bit integer JSON without double rounding loss.
    std::ostringstream report;
    report << std::fixed << std::setprecision(4)
        << "{"
        << "\"originQpc100ns\":" << origin
        << ",\"firstVideoQpc100ns\":" << firstTimestamp
        << ",\"receivedFrames\":" << source.Received()
        << ",\"writtenFrames\":" << writtenFrames
        << ",\"stoppedEarly\":" << (stoppedEarly ? "true" : "false")
        << ",\"sourceEnded\":" << (sourceEnded ? "true" : "false")
        << ",\"duplicatedSlots\":" << duplicates
        << ",\"lateSlots\":" << lateSlots
        << ",\"rejectedFutureFrames\":" << rejectedFutureFrames
        << ",\"startupBlackSlots\":" << startupBlackSlots
        << ",\"resizes\":" << source.Resizes()
        << ",\"maxPipeWriteMs\":" << (maxWrite100ns / 10'000.0)
        << ",\"maxReadbackMs\":" << (maxRead100ns / 10'000.0)
        << ",\"elapsedSeconds\":" << ((Qpc100ns() - origin) / 10'000'000.0)
        << ",\"videoClock\":\"QPC-derived CFR (high-resolution waitable timer); CPU readback, not zero-copy\""
        << ",\"pixelFormat\":\"" << (nv12 ? "nv12" : "bgra") << "\"";
    if (game) WriteAudioJson(report, "audio", game->Stats());
    if (mic) WriteAudioJson(report, "microphone", mic->Stats());
    report << "}";
    SaveRawJson(options.at(L"--report"), report.str());
}

int wmain(int argc, wchar_t** argv) {
    HWND fixtureWindow = nullptr;
    try {
        Apartment apartment;
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        if (argc == 2 && std::wstring(argv[1]) == L"--list-audio-devices") {
            auto enumerator = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
            JsonArray list;
            for (const auto flow : {eRender, eCapture}) {
                winrt::com_ptr<IMMDeviceCollection> collection;
                winrt::check_hresult(enumerator->EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, collection.put()));
                UINT count = 0;
                winrt::check_hresult(collection->GetCount(&count));
                for (UINT index = 0; index < count && index < 256; index++) {
                    winrt::com_ptr<IMMDevice> endpoint;
                    winrt::check_hresult(collection->Item(index, endpoint.put()));
                    LPWSTR id = nullptr;
                    winrt::check_hresult(endpoint->GetId(&id));
                    JsonObject item;
                    Text(item, L"id", id); CoTaskMemFree(id);
                    Text(item, L"kind", flow == eCapture ? L"input" : L"output");
                    winrt::com_ptr<IPropertyStore> properties;
                    winrt::check_hresult(endpoint->OpenPropertyStore(STGM_READ, properties.put()));
                    PROPVARIANT name{};
                    winrt::check_hresult(properties->GetValue(PKEY_Device_FriendlyName, &name));
                    Text(item, L"name", name.vt == VT_LPWSTR ? name.pwszVal : L"Dispositivo de audio");
                    PropVariantClear(&name);
                    list.Append(item);
                }
            }
            std::cout << winrt::to_string(list.Stringify()) << '\n';
            return 0;
        }
        // Standalone, silent test game for end-to-end detection/hotkey verification.
        // It never captures anything; the normal application must select its window.
        if (argc == 2 && std::wstring(argv[1]) == L"--fixture-only") {
            const auto own = CreateFixture();
            fixtureOrigin.store(Qpc100ns());
            const auto deadline = Qpc100ns() + static_cast<int64_t>(900) * 10'000'000;
            while (IsWindow(own) && Qpc100ns() < deadline) {
                MSG message{};
                while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
                    TranslateMessage(&message);
                    DispatchMessageW(&message);
                }
                std::this_thread::sleep_for(std::chrono::milliseconds(5));
            }
            if (IsWindow(own)) DestroyWindow(own);
            return 0;
        }
        struct TimerResolution {
            bool active = timeBeginPeriod(1) == TIMERR_NOERROR;
            ~TimerResolution() { if (active) timeEndPeriod(1); }
        } timerResolution;

        std::map<std::wstring, std::wstring> options;
        bool fixture = false;
        for (int i = 1; i < argc; i++) {
            const std::wstring key = argv[i];
            if (key == L"--fixture") { fixture = true; continue; }
            if (i + 1 >= argc || !options.emplace(key, argv[++i]).second)
                throw std::runtime_error("Invalid native arguments.");
        }
        for (const auto* key : {L"--seconds", L"--fps", L"--audio", L"--microphone", L"--metadata", L"--report", L"--audio-file", L"--mic-file"})
            if (!options.contains(key)) throw std::runtime_error("Missing required native argument.");
        if (fixture == options.contains(L"--window"))
            throw std::runtime_error("Choose exactly one source: fixture or window.");

        HWND window{};
        if (fixture) {
            const int fw = options.contains(L"--fixture-width") ? ParseStrictInt(options.at(L"--fixture-width"), "--fixture-width") : 960;
            const int fh = options.contains(L"--fixture-height") ? ParseStrictInt(options.at(L"--fixture-height"), "--fixture-height") : 540;
            window = fixtureWindow = CreateFixture(fw, fh);
        } else {
            const auto raw = ParseStrictUInt64(options.at(L"--window"), "--window");
            window = reinterpret_cast<HWND>(raw);
        }

        if (_setmode(_fileno(stdout), _O_BINARY) == -1) throw std::runtime_error("Cannot configure binary output.");
        winrt::handle done{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
        if (!done) winrt::throw_last_error();
        std::exception_ptr error;
        std::jthread capture([&] {
            try {
                Capture(window, options, fixture);
                if (fixture && options.contains(L"--exit-delay-ms")) {
                    const auto delay = ParseStrictInt(options.at(L"--exit-delay-ms"), "--exit-delay-ms");
                    if (delay < 0 || delay > 2000) throw std::runtime_error("Invalid fixture exit delay.");
                    std::this_thread::sleep_for(std::chrono::milliseconds(delay));
                }
            } catch (...) { error = std::current_exception(); }
            SetEvent(done.get());
        });
        while (WaitForSingleObject(done.get(), 5) == WAIT_TIMEOUT) {
            MSG message{};
            while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
                TranslateMessage(&message);
                DispatchMessageW(&message);
            }
        }
        capture.join();
        if (fixtureWindow && IsWindow(fixtureWindow)) DestroyWindow(fixtureWindow);
        fixtureWindow = nullptr;
        if (error) std::rethrow_exception(error);
        return 0;
    } catch (const winrt::hresult_error& error) {
        std::cerr << "Capture native HRESULT 0x" << std::hex << static_cast<uint32_t>(error.code().value)
            << ": " << winrt::to_string(error.message()) << '\n';
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
    }
    if (fixtureWindow && IsWindow(fixtureWindow)) DestroyWindow(fixtureWindow);
    return 1;
}
