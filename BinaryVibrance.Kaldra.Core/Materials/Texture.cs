using BinaryVibrance.Kaldra.Core.Geometry;

namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// An opaque handle to a GPU-resident texture (image + mip chain), minted by the engine when the app uploads
/// <see cref="TextureData"/> and handed back to the passes that sample it, in a <see cref="Material"/> or named by a draw
/// or dispatch beside the graph's targets (<see cref="Hosting.SampledTextures"/>). Like
/// <see cref="Mesh"/>, it is just an identity the backend resolves to a real image/view — the describe layer
/// never sees the GPU resource. Textures are app-owned, stable resources (kept until the app releases them), so
/// referencing one from a pass's record closure doesn't break the closure's purity the way capturing per-frame data
/// would.
/// </summary>
/// <param name="Id">Stable, engine-assigned index the backend resolves to its texture store entry.</param>
/// <param name="Width">Level-0 width in texels (for HUDs/logs; the backend owns the real dimensions).</param>
/// <param name="Height">Level-0 height in texels.</param>
/// <param name="Shape">What it is made of, which is what the shader's sampler has to be declared as.</param>
/// <param name="Layers">How many images it holds: an array's layers, a cube's six faces, otherwise 1.</param>
/// <param name="Depth">Level-0 depth in texels: 1 for all but a volume.</param>
public readonly record struct Texture(int Id, int Width, int Height, TextureShape Shape = TextureShape.Flat, int Layers = 1, int Depth = 1)
{
	/// <summary>The handle of texture <paramref name="id"/>, made as <paramref name="descriptor"/> says.</summary>
	/// <param name="id">The engine-assigned index.</param>
	/// <param name="descriptor">What the texture is.</param>
	public Texture(int id, in TextureDescriptor descriptor)
		: this(id, descriptor.Width, descriptor.Height, descriptor.Shape, descriptor.Layers, descriptor.Depth)
	{
	}
}
