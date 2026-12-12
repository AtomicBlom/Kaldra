// Test support: the compute twin of cube_shadow_probe. Thread x tests probe x against a cube depth target by comparison
// (a SamplerCubeShadow read with SampleCmpLevelZero along the probe's offset from the light, against the probe's own
// depth on that face) and writes 1 where it is lit and 0 where it is shadowed to texel x of an (N x 1) R32F storage
// image. Entry computeMain.

#include "kaldra_platform.module.slang"

struct Probes
{
	float4 light;  // xyz: the point the cube was rendered from
	float4 depth;  // xy: CubeFaceProjection.DepthConstants
	float4 points[32];
};

SamplerCubeShadow cube;
RWTexture2D<float> lit;
ConstantBuffer<Probes> probes;

[shader("compute")]
[numthreads(32, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	uint width, height;
	lit.GetDimensions(width, height);
	if (id.x >= width)
		return;
	float3 d = probes.points[id.x].xyz - probes.light.xyz;
	float3 a = abs(d);
	float reference = probes.depth.x + probes.depth.y / max(a.x, max(a.y, a.z));
	lit[uint2(id.x, 0)] = cube.SampleCmpLevelZero(d, reference);
}
