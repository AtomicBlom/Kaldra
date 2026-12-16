// Test support: counts frames in a persistent image. Adds one to texel (0, 0), or sets it to one when the push says this
// is the first frame, since a new persistent image holds nothing defined. Entry computeMain.

#include "kaldra_platform.module.slang"

RWTexture2D<float> total;

struct PushConstants
{
	float4 p; // x = 1 on the first frame, 0 after it
};

KALDRA_PUSH_CONSTANT PushConstants pc;

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	total[id.xy] = pc.p.x > 0.5 ? 1.0 : total[id.xy] + 1.0;
}
