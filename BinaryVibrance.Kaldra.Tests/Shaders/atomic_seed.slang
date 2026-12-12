// Test support: the first of two compute passes over a persistent buffer of counters. It seeds counter 2 with 1000
// by compare-exchange, which succeeds only while the counter still holds the zero a new persistent buffer starts
// with, so it happens on the first frame alone. Entry computeMain.

#include "kaldra_platform.module.slang"

RWStructuredBuffer<Atomic<uint>> counters;

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	counters[2].compareExchange(0, 1000);
}
