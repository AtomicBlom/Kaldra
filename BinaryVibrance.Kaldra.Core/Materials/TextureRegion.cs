namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// A box of a texture's texels: what a part of a texture is written by
/// (<see cref="Hosting.IEngine.UpdateTexture(Texture, TextureRegion, ReadOnlySpan{byte})"/>). A rectangle, counted from an
/// image's top left corner as its rows are, of one image or of several in a row.
/// </summary>
/// <param name="X">The leftmost column.</param>
/// <param name="Y">The topmost row.</param>
/// <param name="Width">How many columns.</param>
/// <param name="Height">How many rows.</param>
/// <param name="Z">The first image: a layer of an array, a face of a cube, or a slice of a volume's depth. 0 in a flat texture.</param>
/// <param name="Depth">How many images: layers, faces or slices.</param>
public readonly record struct TextureRegion(int X, int Y, int Width, int Height, int Z = 0, int Depth = 1)
{
	/// <summary>Every texel of <paramref name="texture"/>'s largest level: all its layers, all its depth.</summary>
	/// <param name="texture">The texture.</param>
	public static TextureRegion All(Texture texture) =>
		new(0, 0, texture.Width, texture.Height, 0, texture.Shape == TextureShape.Volume ? texture.Depth : texture.Layers);

	/// <summary>One whole image of <paramref name="texture"/>: a layer of an array, a face of a cube, or a slice of a volume.</summary>
	/// <param name="texture">The texture.</param>
	/// <param name="layer">Which one, from 0.</param>
	public static TextureRegion Layer(Texture texture, int layer) => new(0, 0, texture.Width, texture.Height, layer);
}
