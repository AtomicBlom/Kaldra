// Test support: a frame graded by a table of colours, for the shaders that differ only in which of the two samplers they
// declare first. #include it after them. The entry points are in each, since the shader build looks for them there.

struct VsOut
{
	float4 position : SV_Position;
	float2 uv : TEXCOORD0;
};

VsOut cover(uint vertexId)
{
	float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
	VsOut output;
	output.uv = uv;
	output.position = KALDRA_FULLSCREEN_POS(uv);
	return output;
}

float4 graded(float2 uv)
{
	const float side = 16.0; // texels along each side of the table
	float3 colour = frame.SampleLevel(uv, 0.0).rgb;
	// A channel's 0 and 1 are the middles of the table's first and last texels
	return table.SampleLevel(colour * (side - 1.0) / side + 0.5 / side, 0.0);
}
