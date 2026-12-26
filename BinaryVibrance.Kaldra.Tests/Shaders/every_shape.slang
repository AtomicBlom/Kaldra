// Test support: a fullscreen pass over a target and a depth target of the graph's and a texture of each shape, in an
// order that puts the two kinds between one another. Each has a stripe of the target to itself, in that order. Entry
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

Sampler2DArray layers;
Sampler2D frame;
Sampler3D volume;
Sampler2DShadow depthMap;
SamplerCube sky;
Sampler2D picture;

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	// All of them, and then one: a stripe then shows its own sampler whatever a compiler makes of the branches
	float4 stripes[6];
	stripes[0] = layers.SampleLevel(float3(0.5, 0.5, 2.0), 0.0);
	stripes[1] = frame.SampleLevel(input.uv, 0.0);
	stripes[2] = volume.SampleLevel(float3(0.5, 0.5, 0.75), 0.0);
	stripes[3] = float4(depthMap.SampleCmpLevelZero(float2(0.9, 0.5), 0.5), depthMap.SampleCmpLevelZero(float2(0.1, 0.5), 0.5), 0.25, 1.0);
	stripes[4] = sky.SampleLevel(float3(0.0, 1.0, 0.0), 0.0);
	stripes[5] = picture.SampleLevel(float2(0.5, 0.5), 0.0);
	return stripes[min(uint(input.uv.x * 6.0), 5u)];
}
