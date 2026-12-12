// Test support: the second compute pass over a persistent buffer of counters, 64 threads racing on each, every frame.
//   0: add 1 per thread, so 64 per frame
//   1: the max of the thread indices, 63
//   2: the min of 500 + thread index against the 1000 seeded before it (atomic_seed), 500
//   3: the first thread ever to compare-exchange it from 0 leaves its index + 1 there
//   4: add 1 for each thread whose compare-exchange on counter 3 found 0, so 1 however many frames run
//   6: add 1 per frame, the frames counted
// Entry computeMain.

#include "kaldra_platform.module.slang"

RWStructuredBuffer<Atomic<uint>> counters;

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	uint i = id.x;
	counters[0].add(1);
	counters[1].max(i);
	counters[2].min(500 + i);
	if (counters[3].compareExchange(0, i + 1) == 0)
		counters[4].add(1);
	if (i == 0)
		counters[6].add(1);
}
