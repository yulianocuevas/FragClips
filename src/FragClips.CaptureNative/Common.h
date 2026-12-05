#pragma once
#include <windows.h>
#include <unknwn.h>
#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Data.Json.h>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <stdexcept>
#include <string>
#include <thread>

namespace fragclips {
inline int64_t Qpc100ns() {
    LARGE_INTEGER value{}, frequency{};
    QueryPerformanceCounter(&value);
    QueryPerformanceFrequency(&frequency);
    return (value.QuadPart / frequency.QuadPart) * 10'000'000 +
        (value.QuadPart % frequency.QuadPart) * 10'000'000 / frequency.QuadPart;
}

inline void AtomicReplaceFile(const std::filesystem::path& provisional, const std::filesystem::path& target) {
    static constexpr int retryDelaysMs[] = {10, 30, 80, 150};
    DWORD lastError = ERROR_SUCCESS;
    for (int attempt = 0; attempt <= 4; attempt++) {
        if (MoveFileExW(provisional.c_str(), target.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
            return;
        lastError = GetLastError();
        if ((lastError != ERROR_SHARING_VIOLATION && lastError != ERROR_ACCESS_DENIED) || attempt == 4)
            break;
        std::this_thread::sleep_for(std::chrono::milliseconds(retryDelaysMs[attempt]));
    }
    std::error_code ignored;
    std::filesystem::remove(provisional, ignored);
    winrt::throw_hresult(HRESULT_FROM_WIN32(lastError));
}

inline void SaveRawJson(const std::filesystem::path& path, const std::string& utf8Json) {
    auto provisional = path;
    provisional += L".writing";
    std::ofstream file(provisional, std::ios::binary | std::ios::trunc);
    if (!file) throw std::runtime_error("Cannot create native metadata/report.");
    file.write(utf8Json.data(), static_cast<std::streamsize>(utf8Json.size()));
    file.flush();
    file.close();
    if (!file) {
        std::error_code ignored;
        std::filesystem::remove(provisional, ignored);
        throw std::runtime_error("Cannot finish native metadata/report.");
    }
    AtomicReplaceFile(provisional, path);
}

inline void SaveJson(const std::filesystem::path& path, const winrt::Windows::Data::Json::JsonObject& json) {
    SaveRawJson(path, winrt::to_string(json.Stringify()));
}

inline void Number(winrt::Windows::Data::Json::JsonObject& object, const wchar_t* key, double value) {
    object.Insert(key, winrt::Windows::Data::Json::JsonValue::CreateNumberValue(value));
}

inline void Text(winrt::Windows::Data::Json::JsonObject& object, const wchar_t* key, const std::wstring& value) {
    object.Insert(key, winrt::Windows::Data::Json::JsonValue::CreateStringValue(value));
}

inline int ParseStrictInt(const std::wstring& value, const char* name) {
    size_t end{};
    const auto parsed = std::stoi(value, &end, 10);
    if (end != value.size()) throw std::runtime_error(std::string("Invalid integer argument: ") + name);
    return parsed;
}

inline uint32_t ParseStrictUInt32(const std::wstring& value, const char* name) {
    size_t end{};
    const auto parsed = std::stoul(value, &end, 10);
    if (end != value.size()) throw std::runtime_error(std::string("Invalid unsigned argument: ") + name);
    return static_cast<uint32_t>(parsed);
}

inline uint64_t ParseStrictUInt64(const std::wstring& value, const char* name) {
    size_t end{};
    const auto parsed = std::stoull(value, &end, 0);
    if (end != value.size()) throw std::runtime_error(std::string("Invalid 64-bit argument: ") + name);
    return static_cast<uint64_t>(parsed);
}

class HighResolutionWaiter {
public:
    HighResolutionWaiter() {
        timer_.attach(CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS));
    }
    void WaitUntilQpc100ns(int64_t dueQpc100ns) const {
        while (true) {
            const auto remaining = dueQpc100ns - Qpc100ns();
            if (remaining <= 0) return;
            if (timer_ && remaining > 5'000) { // > 0.5 ms
                LARGE_INTEGER relative{};
                relative.QuadPart = -(remaining - 2'500);
                if (SetWaitableTimerEx(timer_.get(), &relative, 0, nullptr, nullptr, nullptr, 0)) {
                    WaitForSingleObject(timer_.get(), 50);
                    continue;
                }
            }
            if (remaining > 15'000) std::this_thread::sleep_for(std::chrono::milliseconds(1));
            else std::this_thread::yield();
        }
    }
private:
    winrt::handle timer_;
};

struct Apartment {
    Apartment() { winrt::init_apartment(winrt::apartment_type::multi_threaded); }
    ~Apartment() { winrt::uninit_apartment(); }
};
}
