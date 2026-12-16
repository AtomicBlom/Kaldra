// Test support: a fullscreen pass over an (N x 1) target whose texel 0 takes the frame's number and whose texel x takes
// what texel x - 1 held last frame, so after N frames the row reads back as N consecutive frame numbers, newest first.
// Any other image bound as last frame's breaks the run. Entry vertexMain/fragmentMain.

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

Sampler2D previous;

struct PushConstants
{
	float4 p; // x = the frame's number, yz = the target's size
};

KALDRA_PUSH_CONSTANT PushConstants pc;

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	float2 last = (input.position.xy - float2(1.0, 0.0)) / pc.p.yz; // the middle of the texel to the left
	float value = last.x < 0.0 ? pc.p.x : previous.SampleLevel(last, 0.0).r;
	return float4(value, 0.0, 0.0, 1.0);
}
