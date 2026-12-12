// Test support: a fullscreen pass that samples its one input at the pixel's own uv and writes what it read, so with a
// nearest technique the target is a texel-for-texel copy of the input. Entry vertexMain/fragmentMain.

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

Sampler2D source;

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	return source.Sample(input.uv);
}
