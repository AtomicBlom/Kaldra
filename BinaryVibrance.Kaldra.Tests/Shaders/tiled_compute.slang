// Test support: tiled as a compute pass, writing the texture's red to an R32F storage image where the frame is not
// black, and -1 where it is. Entry computeMain.

#include "kaldra_platform.module.slang"

Sampler2D frame;
Sampler2D pattern; // 4 x 1
RWTexture2D<float> shown;

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	uint width, height;
	shown.GetDimensions(width, height);
	if (id.x >= width || id.y >= height)
		return;
	float2 pixel = float2(id.xy) + 0.5;
	float red = frame.SampleLevel(pixel / float2(width, height), 0.0).r;
	float value = pattern.SampleLevel(float2((pixel.x - 32.0) / 4.0, 0.5), 0.0).r;
	shown[id.xy] = red > 0.0 ? value : -1.0;
}
