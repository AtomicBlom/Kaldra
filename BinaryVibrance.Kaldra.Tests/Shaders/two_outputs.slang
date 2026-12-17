// Test support: a fullscreen pass with two colour outputs, each a constant the other could not be mistaken for, so a
// readback shows which of a pass's images each output reached. Entry vertexMain/fragmentMain.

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

struct PsOut
{
	float4 first : SV_Target0;
	float4 second : SV_Target1;
};

[shader("fragment")]
PsOut fragmentMain(VsOut input)
{
	PsOut output;
	output.first = float4(1, 2, 3, 4);
	output.second = float4(5, 6, 7, 8);
	return output;
}
