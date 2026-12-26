// Test support: a fullscreen pass over a target two texels wide, black on the left and white on the right, for
// sampler_probe_compute to sample. It samples nothing itself. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
	return KALDRA_FULLSCREEN_POS(float2((vertexId << 1) & 2, vertexId & 2));
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target
{
	float texel = position.x < 1.0 ? 0.0 : 1.0;
	return float4(texel, texel, texel, 1.0);
}
