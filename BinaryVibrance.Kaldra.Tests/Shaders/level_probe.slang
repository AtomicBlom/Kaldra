// Test support: reads one level of an uploaded 2D texture at a point. Each probe is a quad over its own pixel, whose four
// vertices agree on where it samples: normal.xy is the texture coordinate, and uv.x the level. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

Sampler2D probed;

struct MeshVertex
{
	// All four MeshStandard attributes are declared so the stage consumes the whole vertex layout.
	[[vk::location(0)]] float3 position : POSITION;
	[[vk::location(1)]] float3 normal : NORMAL;
	[[vk::location(2)]] float2 uv : TEXCOORD;
	[[vk::location(3)]] float4 tangent : TANGENT;
};

struct VsOut
{
	float4 position : SV_Position;
	float3 at : NORMAL;
	float2 level : TEXCOORD0;
	float4 tangent : TANGENT;
};

[shader("vertex")]
VsOut vertexMain(MeshVertex input)
{
	VsOut output;
	output.position = float4(input.position, 1.0);
	output.at = input.normal;
	output.level = input.uv;
	output.tangent = input.tangent;
	return output;
}

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	return probed.SampleLevel(input.at.xy, input.level.x);
}
