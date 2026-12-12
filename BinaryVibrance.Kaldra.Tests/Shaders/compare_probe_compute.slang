// Test support: the compute twin of compare_probe. One thread per pixel reads the one input by comparison (a shadow
// sampler, SampleCmpLevelZero, since compute has no derivatives) at the pixel centre's uv against a reference depth of
// 0.5, and writes 1 where the comparison passes and 0 where it fails to an R32F storage image. Entry computeMain.

#include "kaldra_platform.module.slang"

Sampler2DShadow depthMap;
RWTexture2D<float> passed;

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	uint width, height;
	passed.GetDimensions(width, height);
	if (id.x >= width || id.y >= height)
		return;
	float2 uv = (float2(id.xy) + 0.5) / float2(width, height);
	passed[id.xy] = depthMap.SampleCmpLevelZero(uv, 0.5);
}
