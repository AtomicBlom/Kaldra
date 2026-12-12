// Test support: a depth-only mesh technique for rendering one face of a cube target. Each face pass reads its own
// view-projection (CubeFaceProjection.ViewProjection, the engine's clip-space correction composed in) as its one constants
// buffer; the fragment stage writes nothing but depth. Entry vertexMain/fragmentMain.

#include "kaldra_platform.module.slang"

struct FaceView
{
	float4x4 viewProj;
};

ConstantBuffer<FaceView> face;

struct MeshVertex
{
	// vk::location pins the SPIR-V inputs; the semantics name them for DXIL. All four MeshStandard attributes are
	// declared so the stage consumes the whole vertex layout.
	[[vk::location(0)]] float3 position : POSITION;
	[[vk::location(1)]] float3 normal : NORMAL;
	[[vk::location(2)]] float2 uv : TEXCOORD;
	[[vk::location(3)]] float4 tangent : TANGENT;
};

struct VsOut
{
	float4 position : SV_Position;
	float3 normal : NORMAL;
	float2 uv : TEXCOORD0;
	float4 tangent : TANGENT;
};

[shader("vertex")]
VsOut vertexMain(MeshVertex input)
{
	VsOut output;
	output.position = mul(face.viewProj, float4(input.position, 1.0));
	output.normal = input.normal;
	output.uv = input.uv;
	output.tangent = input.tangent;
	return output;
}

[shader("fragment")]
void fragmentMain(VsOut input)
{
}
