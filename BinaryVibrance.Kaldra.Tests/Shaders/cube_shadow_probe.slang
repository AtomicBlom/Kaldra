// Test support: tests points against a cube depth target by comparison, the way a point light's shadow is read. Pixel x
// of the (N x 1) target is probe x: its offset d from the light picks the face and texel (a SamplerCubeShadow sampled
// along d), and its own depth on that face, depth.x + depth.y / max(|d.x|, |d.y|, |d.z|), is the reference. White
// where the comparison passes (lit), black where it fails (shadowed). Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

struct Probes
{
	float4 light;  // xyz: the point the cube was rendered from
	float4 depth;  // xy: CubeFaceProjection.DepthConstants
	float4 points[32];
};

SamplerCubeShadow cube;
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
	float3 d = probes.points[index].xyz - probes.light.xyz;
	float3 a = abs(d);
	float reference = probes.depth.x + probes.depth.y / max(a.x, max(a.y, a.z));
	float lit = cube.SampleCmpLevelZero(d, reference);
	return float4(lit, lit, lit, 1.0);
}
