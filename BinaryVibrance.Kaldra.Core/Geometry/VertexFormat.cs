using BinaryVibrance.Kaldra.Core.Graph;

namespace BinaryVibrance.Kaldra.Core.Geometry;

/// <summary>
/// Backend-neutral vertex-attribute formats — the element type of one attribute in a <see cref="VertexLayout"/>.
/// Deliberately separate from <see cref="Format"/> (which is render-target / texture oriented and has no
/// three-component float concept): a vertex attribute is just a small tuple of 32-bit floats today. The
/// backend maps each to its concrete API format (e.g. <see cref="Float3"/> → <c>VK_FORMAT_R32G32B32_SFLOAT</c> /
/// <c>DXGI_FORMAT_R32G32B32_FLOAT</c>). Grow this deliberately as layouts need more (packed colours, integer
/// bone indices for skinning).
/// </summary>
public enum VertexFormat
{
	/// <summary>One 32-bit float.</summary>
	Float,

	/// <summary>Two 32-bit floats (e.g. a UV).</summary>
	Float2,

	/// <summary>Three 32-bit floats (e.g. a position or normal).</summary>
	Float3,

	/// <summary>Four 32-bit floats (e.g. a tangent, a colour, or one row of an instance transform).</summary>
	Float4,

	/// <summary>Four 32-bit unsigned integers — the four bone indices of a skinned vertex's <c>JOINTS</c> attribute.</summary>
	UInt4,

	/// <summary>Four 16-bit floats (8 bytes) — a half-precision colour or other packed four-channel attribute (the UI vertex's premultiplied RGBA16F).</summary>
	Half4,

	/// <summary>Four 8-bit unsigned-normalized channels packed into one 32-bit word (4 bytes) — a packed RGBA8 colour the GPU unpacks to a float4 in [0,1] (a compact per-vertex colour, e.g. Dear ImGui's vertex colour).</summary>
	UNorm4,

	/// <summary>One 32-bit unsigned integer, which the shader reads as a <c>uint</c>: the layer of an array texture, or an id.
	/// Hand it to the fragment stage as <c>nointerpolation</c>.</summary>
	UInt,
}
