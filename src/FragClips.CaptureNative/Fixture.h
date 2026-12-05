#pragma once
#include "Common.h"
namespace fragclips {
extern std::atomic<int64_t> fixtureOrigin;
HWND CreateFixture(int width=960,int height=540);
}
