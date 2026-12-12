// Rebuilding a pixel's world position from the depth target it was rendered into. A shader imports this module rather
// than including it:
//
//     import "kaldra_depth.module.slang";
//
// A module is compiled in a scope of its own, so names the importing shader declares cannot reach the code here: a
// shader may name a ConstantBuffer `mul` and kaldraWorldFromDepth still calls the built-in mul. The defines a compile is
// given reach the module as they reach the shader.
module kaldra_depth;

#include "kaldra_platform.module.slang"

// World position of a screen uv (0..1, top-left origin) at a depth read from a depth target, through the inverse of the
// view-projection that depth was rendered with (Camera.InverseViewProjection). See KALDRA_UV_TO_CLIP.
public float3 kaldraWorldFromDepth(float4x4 inverseViewProjection, float2 uv, float depth)
{
	float4 world = mul(inverseViewProjection, KALDRA_UV_TO_CLIP(uv, depth));
	return world.xyz / world.w;
}
