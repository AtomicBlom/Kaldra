// Test support: a compute pass over a storage image that writes each texel's row-major index plus one, so a readback
// shows whether a dispatch reached every texel (none left at the zero a fresh image holds) and no other. Threads past
// the image's edge, where the last groups overhang it, return early. Entry computeMain.

#include "kaldra_platform.module.slang"

RWTexture2D<float> covered;

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID)
{
	uint width, height;
	covered.GetDimensions(width, height);
	if (id.x >= width || id.y >= height)
		return;
	covered[id.xy] = float(id.y * width + id.x + 1);
}
