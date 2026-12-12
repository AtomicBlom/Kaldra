// Test support: a compute pass that reads a GPU buffer of counters as a read-only structured buffer and writes
// counter x to texel x of a storage image, as a float (exact for the small counts it holds). Entry computeMain.

#include "kaldra_platform.module.slang"

StructuredBuffer<uint> counters;
RWTexture2D<float> copied;

[shader("compute")]
[numthreads(8, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	copied[uint2(id.x, 0)] = float(counters[id.x]);
}
