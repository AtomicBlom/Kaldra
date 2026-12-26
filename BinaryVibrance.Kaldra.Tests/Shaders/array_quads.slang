// Test support: quads that show one layer of an array texture each. The vertex half is
// texture_quads.module.slang. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"
#include "texture_quads.module.slang"

Sampler2DArray pictures;

[shader("vertex")]
VsOut vertexMain(float2 corner : CORNER, Quad quad)
{
	return placeQuad(corner, quad);
}

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	// Both, and then one of them: WGSL allows a sample that picks its own level only where every pixel makes it
	float4 sized = pictures.Sample(float3(input.uv, input.picture));
	float4 level = pictures.SampleLevel(float3(input.uv, input.picture), max(input.look.y, 0.0));
	return input.look.y < 0.0 ? sized : level;
}
