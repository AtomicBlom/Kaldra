// Test support: the compute twin of world_from_depth. One thread per pixel rebuilds the pixel's world position from a
// depth target at its centre's uv ((pixel + 0.5) / size), and writes x, y and z to three R32F storage images: the
// single-channel 32-bit float is what every backend can bind read-write. Entry computeMain.

#include "kaldra_platform.module.slang"

struct View
{
	float4x4 inverseViewProjection;
};

Sampler2D depthMap;
RWTexture2D<float> worldX;
RWTexture2D<float> worldY;
RWTexture2D<float> worldZ;
ConstantBuffer<View> view;

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	uint width, height;
	worldX.GetDimensions(width, height);
	if (id.x >= width || id.y >= height)
		return;
	float2 uv = (float2(id.xy) + 0.5) / float2(width, height);
	float depth = depthMap.SampleLevel(uv, 0.0).r;
	float3 world = kaldraWorldFromDepth(view.inverseViewProjection, uv, depth);
	worldX[id.xy] = world.x;
	worldY[id.xy] = world.y;
	worldZ[id.xy] = world.z;
}
