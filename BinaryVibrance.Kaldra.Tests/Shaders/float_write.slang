// Test support: a fullscreen pass over an (N x 1) target that writes texel x of a constants block to pixel x, unchanged,
// so a 32-bit float target can be checked for holding exactly what was written. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

struct Texels
{
	float4 values[4];
};

ConstantBuffer<Texels> texels;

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

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	return texels.values[uint(input.position.x)];
}
