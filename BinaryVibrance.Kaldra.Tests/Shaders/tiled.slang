// Test support: a fullscreen pass that lays a texture over a frame, a texel to a pixel, with the texture's 0 in the middle
// of the frame. Its coordinates run far past both ends of 0..1, so what shows is the technique's address mode. Red is the
// frame's, green the texture's. Entry vertexMain/fragmentMain.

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

Sampler2D frame;
Sampler2D pattern; // 4 x 1

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	float shown = pattern.SampleLevel(float2((input.position.x - 32.0) / 4.0, 0.5), 0.0).r;
	return float4(frame.SampleLevel(input.uv, 0.0).r, shown, 0.0, 1.0);
}
