// Test support: history_shift as a compute pass writing a storage image. Texel 0 takes the frame's number and texel x
// what texel x - 1 held last frame. Entry computeMain.

#include "kaldra_platform.module.slang"

Sampler2D previous;
RWTexture2D<float> current;

struct PushConstants
{
	float4 p; // x = the frame's number, yz = the target's size
};

KALDRA_PUSH_CONSTANT PushConstants pc;

[shader("compute")]
[numthreads(8, 1, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	float2 last = (float2(id.xy) + float2(-0.5, 0.5)) / pc.p.yz; // the middle of the texel to the left
	current[id.xy] = last.x < 0.0 ? pc.p.x : previous.SampleLevel(last, 0.0).r;
}
