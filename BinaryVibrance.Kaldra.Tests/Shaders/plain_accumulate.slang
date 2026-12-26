// Test support: a compute pass over a persistent buffer of counters that adds x + 1 to counter x by an ordinary read and
// write, each thread to its own. The atomic shaders leave one thing untried: Vulkan's validation layer counts an atomic as
// a read alone, so it can't tell that a later pass doesn't wait for one. Entry computeMain.

#include "kaldra_platform.module.slang"

RWStructuredBuffer<uint> counters;

[shader("compute")]
[numthreads(8, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	counters[id.x] = counters[id.x] + id.x + 1;
}
