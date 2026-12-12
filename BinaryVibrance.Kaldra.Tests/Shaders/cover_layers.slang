// Test support: a compute pass dispatched over a cube target, one group deep per face, that marks a strip of six
// face-sized squares side by side with the face each thread's SV_DispatchThreadID.z named (face + 1, so a square no
// layer reached stays at the zero a fresh image holds). The strip is as tall as a face is wide. The cube is sampled
// only so the pass reads it as declared; its far-plane clear adds nothing. Entry computeMain.

#include "kaldra_platform.module.slang"

SamplerCube cube;
RWTexture2D<float> strip;

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	uint width, side;
	strip.GetDimensions(width, side);
	if (id.x >= side || id.y >= side || id.z * side + id.x >= width)
		return;
	float stored = cube.SampleLevel(float3(1.0, 0.0, 0.0), 0.0).r;
	strip[uint2(id.z * side + id.x, id.y)] = float(id.z + 1) + step(2.0, stored);
}
