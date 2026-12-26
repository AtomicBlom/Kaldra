// Test support: reads the one input at four places along it and writes them to a storage image four pixels wide, so the
// row says which sampler read it: inside the picture between its two texels, twice past its right edge, and once past its
// left. Entry computeMain.

#include "kaldra_platform.module.slang"

Sampler2D pattern;
RWTexture2D<float> reads;

[shader("compute")]
[numthreads(4, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	const float places[4] = { 0.4, 1.25, 1.6, -0.7 };
	reads[id.xy] = pattern.SampleLevel(float2(places[min(id.x, 3)], 0.5), 0.0).r;
}
