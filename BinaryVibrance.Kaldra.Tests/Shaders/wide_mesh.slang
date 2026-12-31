// Test support: a draw of vertices that a compute pass wrote, in a layout that no mesh has. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

struct VsIn
{
	float4 corner : CORNER;
	float4 worth : WORTH;
};

struct VsOut
{
	float4 position : SV_Position;
	float worth : TEXCOORD0;
};

[shader("vertex")]
VsOut vertexMain(VsIn input)
{
	VsOut output;
	output.position = KALDRA_FULLSCREEN_POS(input.corner.xy);
	output.worth = input.worth.x + input.worth.y + input.worth.z + input.worth.w;
	return output;
}

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	return float4(input.worth, 0.0, 0.0, 1.0);
}
