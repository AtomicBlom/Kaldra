// Test support: reads a cube depth target along known directions. Pixel x of the (N x 1) target is probe x: the cube is
// sampled plainly (a SamplerCube, nearest) along probe.xyz - light.xyz, and the stored depth written to red. Entry
// vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

struct Probes
{
	float4 light;  // xyz: the point the cube was rendered from
	float4 depth;  // xy: CubeFaceProjection.DepthConstants
	float4 points[32];
};

SamplerCube cube;
ConstantBuffer<Probes> probes;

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
	uint index = uint(input.position.x);
	float3 direction = probes.points[index].xyz - probes.light.xyz;
	float stored = cube.SampleLevel(direction, 0.0).r;
	return float4(stored, 0.0, 0.0, 1.0);
}
