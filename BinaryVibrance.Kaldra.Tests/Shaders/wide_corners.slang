// Test support: writes the four corners of a square over the whole target into a vertex buffer, as wide_mesh reads them.
// Entry computeMain.

#include "kaldra_platform.module.slang"

struct Vertex
{
	float4 corner;
	float4 worth;
};

RWStructuredBuffer<Vertex> vertices;

[shader("compute")]
[numthreads(4, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	vertices[id.x].corner = float4(float(id.x & 1), float(id.x >> 1), 0.0, 0.0);
	vertices[id.x].worth = float4(1.0, 2.0, 4.0, 8.0);
}
