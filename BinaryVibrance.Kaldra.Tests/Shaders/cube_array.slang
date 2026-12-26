// Test support: a sampler of a shape no Kaldra texture has, for a technique that must be refused. Entry
// vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

SamplerCubeArray unfillable;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
	return KALDRA_FULLSCREEN_POS(float2((vertexId << 1) & 2, vertexId & 2));
}

[shader("fragment")]
float4 fragmentMain() : SV_Target
{
	return unfillable.SampleLevel(float4(0.0, 0.0, 1.0, 0.0), 0.0);
}
