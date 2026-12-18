// Test support: a fullscreen pass that writes depth only, rising with the horizontal UV (0 at the left edge, 1 at the
// right), so a depth target holds known values for a comparison sample to be checked against. Entry
// vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

struct VsOut
{
	float4 position : SV_Position;
	float2 uv : TEXCOORD0;
};

[shader("vertex")]
VsOut vertexMain(uint vertexId : SV_VertexID)
{
	float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
	VsOut output;
	output.uv = uv;
	output.position = KALDRA_FULLSCREEN_POS(uv);
	return output;
}

// The depth goes out in a struct: Slang's Metal target writes a bare float returned as SV_Depth to colour 0 instead.
struct DepthOut
{
	float depth : SV_Depth;
};

[shader("fragment")]
DepthOut fragmentMain(VsOut input)
{
	DepthOut output;
	output.depth = input.uv.x;
	return output;
}
