// Test support: quads that show one face of a cube texture each, the right way up. The vertex half is
// texture_quads.module.slang. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"
#include "texture_quads.module.slang"

SamplerCube pictures;

[shader("vertex")]
VsOut vertexMain(float2 corner : CORNER, Quad quad)
{
	return placeQuad(corner, quad);
}

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	// The direction that lands on the face's uv, by the face order every API shares: +X, -X, +Y, -Y, +Z, -Z
	float2 at = input.uv * 2.0 - 1.0;
	float3 direction = input.picture == 0 ? float3(1.0, -at.y, -at.x)
		: input.picture == 1 ? float3(-1.0, -at.y, at.x)
		: input.picture == 2 ? float3(at.x, 1.0, at.y)
		: input.picture == 3 ? float3(at.x, -1.0, -at.y)
		: input.picture == 4 ? float3(at.x, -at.y, 1.0)
		: float3(-at.x, -at.y, -1.0);
	// Both, and then one of them: WGSL allows a sample that picks its own level only where every pixel makes it
	float4 sized = pictures.Sample(direction);
	float4 level = pictures.SampleLevel(direction, max(input.look.y, 0.0));
	return input.look.y < 0.0 ? sized : level;
}
