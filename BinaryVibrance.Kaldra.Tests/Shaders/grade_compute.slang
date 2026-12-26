// Test support: grade as a compute pass. It writes the graded colour's red, which the table makes from the frame's blue,
// to an R32F storage image. Entry computeMain.

#include "kaldra_platform.module.slang"

Sampler2D frame;
Sampler3D table;
RWTexture2D<float> graded;

static const float side = 16.0; // texels along each side of the table

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	uint width, height;
	graded.GetDimensions(width, height);
	if (id.x >= width || id.y >= height)
		return;
	float3 colour = frame.SampleLevel((float2(id.xy) + 0.5) / float2(width, height), 0.0).rgb;
	graded[id.xy] = table.SampleLevel(colour * (side - 1.0) / side + 0.5 / side, 0.0).r;
}
