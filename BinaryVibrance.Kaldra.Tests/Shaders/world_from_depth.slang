// Test support: a fullscreen pass that rebuilds each pixel's world position from a depth target, through the inverse of
// the view-projection that depth was rendered with (kaldraWorldFromDepth). Writes the position to xyz and the depth it
// read to w, for an Rgba32F target. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"
import "kaldra_depth.module.slang";

struct View
{
	float4x4 inverseViewProjection;
};

Sampler2D depthMap;
ConstantBuffer<View> view;

struct VsOut
{
	float4 position : SV_Position;
	float2 uv : TEXCOORD0;
};

[shader("vertex")]
VsOut vertexMain(uint vertexId : SV_VertexID)
{
	float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
	VsOut output;
	output.uv = uv;
	output.position = KALDRA_FULLSCREEN_POS(uv);
	return output;
}

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	float depth = depthMap.Sample(input.uv).r;
	return float4(kaldraWorldFromDepth(view.inverseViewProjection, input.uv, depth), depth);
}
