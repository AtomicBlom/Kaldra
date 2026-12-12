// Test support: world_from_depth with its constant buffer named `mul`, which hides the built-in mul throughout this
// shader. kaldraWorldFromDepth comes from an imported module, compiled in its own scope, so it still multiplies by the
// matrix; were the function compiled into this shader instead (an #include), this file would fail to compile, with
// "no call operation found" on the function's mul. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"
import "kaldra_depth.module.slang";

struct View
{
	float4x4 inverseViewProjection;
};

Sampler2D depthMap;
ConstantBuffer<View> mul;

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
	return float4(kaldraWorldFromDepth(mul.inverseViewProjection, input.uv, depth), depth);
}
