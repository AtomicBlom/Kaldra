// Test support: grade as a draw of a mesh, a square whose corners are the target's. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

Sampler2D frame;
Sampler3D table;

#include "grade.module.slang"

[shader("vertex")]
VsOut vertexMain(float2 corner : CORNER)
{
	VsOut output;
	output.uv = corner;
	output.position = KALDRA_FULLSCREEN_POS(corner);
	return output;
}

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	return graded(input.uv);
}
