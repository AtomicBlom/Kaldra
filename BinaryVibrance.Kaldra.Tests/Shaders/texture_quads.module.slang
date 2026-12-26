// Test support: the vertex half of the shaders that show a texture of each shape (flat_quads, array_quads, cube_quads,
// volume_quads). An instance is a quad placed in the target's own 0..1, the uvs of its corners, which layer or face of the
// texture it shows, and how deep into a volume and which mip level to sample. #include it after kaldra_platform.

struct Quad
{
	float4 rect : RECT;      // left, top, right, bottom in the target's 0..1
	float4 uvs : UVS;        // the same, in the texture
	uint picture : PICTURE;  // an array's layer or a cube's face
	float2 look : LOOK;      // x: depth into a volume, 0..1; y: mip level, or below 0 for the one the quad's size asks for
};

struct VsOut
{
	float4 position : SV_Position;
	float2 uv : TEXCOORD0;
	nointerpolation uint picture : TEXCOORD1;
	nointerpolation float2 look : TEXCOORD2;
};

// Inlined, because a vertex input struct passed to a function comes out as invalid WGSL
[ForceInline]
VsOut placeQuad(float2 corner, Quad quad)
{
	VsOut output;
	output.position = KALDRA_FULLSCREEN_POS(lerp(quad.rect.xy, quad.rect.zw, corner));
	output.uv = lerp(quad.uvs.xy, quad.uvs.zw, corner);
	output.picture = quad.picture;
	output.look = quad.look;
	return output;
}
