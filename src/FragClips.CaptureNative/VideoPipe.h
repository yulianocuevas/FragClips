#pragma once
#include "Common.h"
#include <sddl.h>
#include <algorithm>
#include <vector>

namespace fragclips {
// One producer and one encoder, bounded kernel buffer, overlapped I/O with explicit timeouts,
// local current-user read-only client ACE and optional client PID verification.
class VideoPipe {
public:
    explicit VideoPipe(const std::wstring& name) {
        const std::wstring prefix = L"\\\\.\\pipe\\FragClips.Video.";
        if (!name.starts_with(prefix) || name.size() != prefix.size() + 32 ||
            name.substr(prefix.size()).find_first_not_of(L"0123456789abcdef") != std::wstring::npos)
            throw std::runtime_error("Invalid private video pipe name.");

        winrt::handle token;
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, token.put())) winrt::throw_last_error();
        DWORD bytes{};
        GetTokenInformation(token.get(), TokenUser, nullptr, 0, &bytes);
        std::vector<uint8_t> user(bytes);
        if (!GetTokenInformation(token.get(), TokenUser, user.data(), bytes, &bytes)) winrt::throw_last_error();
        LPWSTR sid{};
        if (!ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(user.data())->User.Sid, &sid)) winrt::throw_last_error();
        // Grant SYSTEM full access and current user read-only client access (server handle already has write rights).
        const auto sddl = L"D:P(A;;GA;;;SY)(A;;GR;;;" + std::wstring(sid) + L")";
        LocalFree(sid);

        PSECURITY_DESCRIPTOR descriptor{};
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1, &descriptor, nullptr))
            winrt::throw_last_error();
        SECURITY_ATTRIBUTES security{sizeof(SECURITY_ATTRIBUTES), descriptor, FALSE};

        const auto pipe = CreateNamedPipeW(
            name.c_str(),
            PIPE_ACCESS_OUTBOUND | FILE_FLAG_FIRST_PIPE_INSTANCE | FILE_FLAG_OVERLAPPED,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            1, 8 * 1024 * 1024, 0, 5000, &security);
        const auto error = GetLastError();
        LocalFree(descriptor);
        if (pipe == INVALID_HANDLE_VALUE) winrt::throw_hresult(HRESULT_FROM_WIN32(error));
        pipe_.attach(pipe);

        ioEvent_.attach(CreateEventW(nullptr, TRUE, FALSE, nullptr));
        if (!ioEvent_) winrt::throw_last_error();
    }

    void Connect(DWORD timeoutMs = 20000, DWORD expectedClientPid = 0) {
        ResetEvent(ioEvent_.get());
        OVERLAPPED overlapped{};
        overlapped.hEvent = ioEvent_.get();
        if (!ConnectNamedPipe(pipe_.get(), &overlapped)) {
            const auto error = GetLastError();
            if (error == ERROR_IO_PENDING) {
                const auto wait = WaitForSingleObject(ioEvent_.get(), timeoutMs);
                if (wait != WAIT_OBJECT_0) {
                    CancelIoEx(pipe_.get(), &overlapped);
                    DWORD ignored{};
                    GetOverlappedResult(pipe_.get(), &overlapped, &ignored, TRUE);
                    throw std::runtime_error("Video pipe connection timed out waiting for encoder.");
                }
                DWORD transferred{};
                if (!GetOverlappedResult(pipe_.get(), &overlapped, &transferred, FALSE)) {
                    const auto resultError = GetLastError();
                    if (resultError != ERROR_PIPE_CONNECTED) winrt::throw_hresult(HRESULT_FROM_WIN32(resultError));
                }
            } else if (error != ERROR_PIPE_CONNECTED) {
                winrt::throw_hresult(HRESULT_FROM_WIN32(error));
            }
        }
        if (expectedClientPid != 0) {
            ULONG clientPid{};
            if (!GetNamedPipeClientProcessId(pipe_.get(), &clientPid) || clientPid != expectedClientPid) {
                DisconnectNamedPipe(pipe_.get());
                throw std::runtime_error("Unexpected process attempted to connect to the private video pipe.");
            }
        }
    }

    void Write(const uint8_t* data, size_t size, DWORD timeoutMs = 10000) {
        while (size) {
            ResetEvent(ioEvent_.get());
            OVERLAPPED overlapped{};
            overlapped.hEvent = ioEvent_.get();
            DWORD written{};
            const auto chunk = static_cast<DWORD>(std::min(size, static_cast<size_t>(1 << 20)));
            if (!WriteFile(pipe_.get(), data, chunk, &written, &overlapped)) {
                const auto error = GetLastError();
                if (error != ERROR_IO_PENDING) winrt::throw_hresult(HRESULT_FROM_WIN32(error));
                const auto wait = WaitForSingleObject(ioEvent_.get(), timeoutMs);
                if (wait != WAIT_OBJECT_0) {
                    CancelIoEx(pipe_.get(), &overlapped);
                    DWORD ignored{};
                    GetOverlappedResult(pipe_.get(), &overlapped, &ignored, TRUE);
                    throw std::runtime_error("Video pipe write timed out due to encoder stall.");
                }
                if (!GetOverlappedResult(pipe_.get(), &overlapped, &written, FALSE))
                    winrt::throw_last_error();
            }
            if (!written) throw std::runtime_error("Video pipe closed while writing frame.");
            data += written;
            size -= written;
        }
    }

private:
    winrt::handle pipe_;
    winrt::handle ioEvent_;
};
}
