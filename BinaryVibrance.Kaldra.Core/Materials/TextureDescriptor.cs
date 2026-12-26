using System.Numerics;

namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// Everything about a texture but its texels: its shape, its size, its format, and how many mip levels it has. Made by
/// the factory for its shape, so there is no describing a flat texture with four layers, or a cube that isn't square.
/// Give one to <see cref="Hosting.IEngine.CreateTexture(in TextureDescriptor)"/> for a blank texture to fill in.
/// </summary>
public readonly record struct TextureDescriptor
{
	private TextureDescriptor(TextureShape shape, int width, int height, int layers, int depth, TextureFormat format, bool mips)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(layers);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(depth);
		Shape = shape;
		Width = width;
		Height = height;
		Layers = layers;
		Depth = depth;
		Format = format;
		MipLevels = mips ? BitOperations.Log2((uint)Math.Max(Math.Max(width, height), depth)) + 1 : 1;
	}

	/// <summary>What the texture is made of, and which sampler reads it.</summary>
	public TextureShape Shape { get; }

	/// <summary>Width of the largest level, in texels.</summary>
	public int Width { get; }

	/// <summary>Height of the largest level, in texels.</summary>
	public int Height { get; }

	/// <summary>How many images it holds: an array's layers, a cube's six faces, otherwise 1. Every mip level has all of them.</summary>
	public int Layers { get; }

	/// <summary>How many texels deep the largest level is: 1 for all but a volume. It halves down the mips as width and height do.</summary>
	public int Depth { get; }

	/// <summary>The pixel encoding.</summary>
	public TextureFormat Format { get; }

	/// <summary>How many mip levels each layer has: 1 without mips, otherwise as many as it takes to reach one texel.</summary>
	public int MipLevels { get; }

	/// <summary>One image of <paramref name="width"/>×<paramref name="height"/>.</summary>
	/// <param name="width">Width in texels.</param>
	/// <param name="height">Height in texels.</param>
	/// <param name="format">The pixel encoding.</param>
	/// <param name="mips">Whether it has smaller levels, down to one texel.</param>
	public static TextureDescriptor Flat(int width, int height, TextureFormat format, bool mips = false) =>
		new(TextureShape.Flat, width, height, layers: 1, depth: 1, format, mips);

	/// <summary><paramref name="layers"/> images of <paramref name="width"/>×<paramref name="height"/>, picked by a whole number.</summary>
	/// <param name="width">Width of every layer in texels.</param>
	/// <param name="height">Height of every layer in texels.</param>
	/// <param name="layers">How many. 256 can be counted on everywhere; see <see cref="Hosting.EngineCapabilities.MaxTextureLayers"/>.</param>
	/// <param name="format">The pixel encoding, the same for every layer.</param>
	/// <param name="mips">Whether each layer has smaller levels of its own, down to one texel.</param>
	public static TextureDescriptor Array(int width, int height, int layers, TextureFormat format, bool mips = false) =>
		new(TextureShape.Array, width, height, layers, depth: 1, format, mips);

	/// <summary>The six faces of a cube, each <paramref name="size"/> texels square.</summary>
	/// <param name="size">The edge of a face in texels.</param>
	/// <param name="format">The pixel encoding, the same for every face.</param>
	/// <param name="mips">Whether each face has smaller levels, down to one texel.</param>
	public static TextureDescriptor Cube(int size, TextureFormat format, bool mips = false) =>
		new(TextureShape.Cube, size, size, layers: 6, depth: 1, format, mips);

	/// <summary>One image <paramref name="depth"/> texels deep, filtered across its depth.</summary>
	/// <param name="width">Width in texels.</param>
	/// <param name="height">Height in texels.</param>
	/// <param name="depth">Depth in texels.</param>
	/// <param name="format">The pixel encoding.</param>
	/// <param name="mips">Whether it has smaller levels, each half as wide, high and deep. Leave it off for a table that is
	/// looked up rather than looked at (colour grading): its coordinates jump from pixel to pixel, which the GPU takes for
	/// a texture far away, and answers from a small level.</param>
	public static TextureDescriptor Volume(int width, int height, int depth, TextureFormat format, bool mips = false) =>
		new(TextureShape.Volume, width, height, layers: 1, depth, format, mips);

	/// <summary>The size of one image at mip level <paramref name="mip"/>: each side halved that many times, never below one texel.</summary>
	/// <param name="mip">The level, 0 for the largest.</param>
	public (int Width, int Height, int Depth) SizeAt(int mip) =>
		(Math.Max(1, Width >> mip), Math.Max(1, Height >> mip), Math.Max(1, Depth >> mip));

	/// <summary>What it is in words, for a message: <c>an array of 256 layer(s), each 16×16</c>.</summary>
	public override string ToString() => Shape switch
	{
		TextureShape.Array => $"an array of {Layers} layer(s), each {Width}×{Height}",
		TextureShape.Cube => $"a cube of six faces, each {Width}×{Height}",
		TextureShape.Volume => $"a {Width}×{Height}×{Depth} volume",
		_ => $"a flat {Width}×{Height} texture",
	};
}
