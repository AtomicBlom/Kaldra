// Test support: writes the four corners of a square over the whole target into a vertex buffer, as wide_mesh reads them.
// Entry computeMain.

#include "kaldra_platform.module.slang"

RWStructuredBuffer<float4> halves; // two to a vertex: its corner and nothing, and then what it is worth

[shader("compute")]
[numthreads(4, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	halves[id.x * 2] = float4(float(id.x & 1), float(id.x >> 1), 0.0, 0.0);
	halves[id.x * 2 + 1] = float4(1.0, 2.0, 4.0, 8.0);
}
