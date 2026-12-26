// Test support: a fullscreen pass that grades a frame by a table of colours, the frame's sampler first. Entry
// vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

Sampler2D frame;
Sampler3D table;

#include "grade.module.slang"

[shader("vertex")]
VsOut vertexMain(uint vertexId : SV_VertexID)
{
	return cover(vertexId);
}

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	return graded(input.uv);
}
