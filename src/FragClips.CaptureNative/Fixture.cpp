#include "Fixture.h"
#include <cmath>

namespace fragclips {
std::atomic<int64_t> fixtureOrigin{0};
static LRESULT CALLBACK FixtureProc(HWND window, UINT message, WPARAM wParam, LPARAM lParam) {
    if (message == WM_TIMER) { InvalidateRect(window, nullptr, FALSE); return 0; }
    if (message == WM_PAINT) {
        PAINTSTRUCT paint{};
        const auto dc = BeginPaint(window, &paint);
        RECT bounds{};
        GetClientRect(window, &bounds);
        const auto origin = fixtureOrigin.load();
        const auto t = origin ? (Qpc100ns() - origin) / 10'000'000.0 : 0.0;
        const auto phase = t - std::floor(t);
        const auto bright = origin && phase >= 0.5 && phase < 0.6;
        auto brush = CreateSolidBrush(bright ? RGB(235, 235, 235) : RGB(15, 20, 32));
        FillRect(dc, &bounds, brush);
        DeleteObject(brush);
        RECT moving{static_cast<LONG>(std::fmod(t * 180.0, 800.0)), 360, 0, 430};
        moving.right = moving.left + 100;
        brush = CreateSolidBrush(RGB(96, 219, 183));
        FillRect(dc, &moving, brush);
        DeleteObject(brush);
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, bright ? RGB(15, 20, 32) : RGB(235, 240, 250));
        const auto label = L"FRAGCLIPS | WGC + audio de este proceso | " + std::to_wstring(t) + L" s";
        TextOutW(dc, 40, 40, label.c_str(), static_cast<int>(label.size()));
        EndPaint(window, &paint);
        return 0;
    }
    if (message == WM_CLOSE) { DestroyWindow(window); return 0; }
    return DefWindowProcW(window, message, wParam, lParam);
}
HWND CreateFixture(int width,int height) {
    if(width<64 || width>3840 || height<64 || height>2160 || width%2 || height%2)throw std::runtime_error("Invalid fixture dimensions.");
    WNDCLASSW cls{};
    cls.lpfnWndProc = FixtureProc;
    cls.hInstance = GetModuleHandleW(nullptr);
    cls.lpszClassName = L"FragClipsCaptureFixture";
    cls.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    if (!RegisterClassW(&cls) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) winrt::throw_last_error();
    const auto window = CreateWindowExW(0, cls.lpszClassName, L"FragClips — prueba local de captura",
        WS_POPUP | WS_VISIBLE, 60, 60, width, height, nullptr, nullptr, cls.hInstance, nullptr);
    if (!window) winrt::throw_last_error();
    SetTimer(window, 1, 8, nullptr);
    UpdateWindow(window);
    return window;
}
}
