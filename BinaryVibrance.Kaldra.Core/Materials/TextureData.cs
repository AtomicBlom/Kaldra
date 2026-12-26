using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Core.Hosting;

namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// A neutral, GPU-API-free texture: what it is (<see cref="Descriptor"/>) and the texels of all its mip levels — the
/// engine-boundary type <see cref="IEngine.CreateTexture(TextureData)"/> consumes. Produced by an asset loader
/// (<c>BinaryVibrance.Kaldra.Assets</c>) or built directly from raw pixels; the backend's texture store turns it into a
/// sampled image. Mips are generated here on the CPU (<see cref="MipFilter"/>) so every backend uploads byte-identical
/// level data — the cleanest path to cross-backend pixel parity and the reason no GPU blit/mip-gen plumbing is needed.
/// <para>
/// All of it is in the app's memory at once. For something big, make the texture blank
/// (<see cref="IEngine.CreateTexture(in TextureDescriptor)"/>) and write it a layer at a time instead.
/// </para>
/// </summary>
public sealed class TextureData
{
	/// <summary>What the texture is: its shape, size, format and how many mip levels each layer has.</summary>
	public TextureDescriptor Descriptor { get; }

	/// <summary>The pixel encoding (drives the sampled image format the backend picks).</summary>
	public TextureFormat Format => Descriptor.Format;

	/// <summary>Level-0 width in texels.</summary>
	public int Width => Descriptor.Width;

	/// <summary>Level-0 height in texels.</summary>
	public int Height => Descriptor.Height;

	/// <summary>
	/// Every level of every layer: the first layer's mip chain, largest first, then the next layer's, so
	/// <c>Levels[layer * Descriptor.MipLevels + mip]</c>. A flat texture or a volume has one layer, and a cube has six, its
	/// faces.
	/// </summary>
	public IReadOnlyList<MipLevel> Levels { get; }

	private TextureData(in TextureDescriptor descriptor, IReadOnlyList<MipLevel> levels)
	{
		Descriptor = descriptor;
		Levels = levels;
	}

	/// <summary>
	/// Build a <see cref="TextureData"/> from tightly packed RGBA8 pixels, optionally generating the full mip
	/// chain down to 1×1 with a deterministic integer box filter (so every backend uploads identical mips).
	/// </summary>
	/// <param name="width">Image width in texels (positive).</param>
	/// <param name="height">Image height in texels (positive).</param>
	/// <param name="rgba">Row-major RGBA8 texels; length must equal <c>width*height*4</c>.</param>
	/// <param name="format">The pixel encoding.</param>
	/// <param name="generateMips">When true (default), produce levels down to 1×1; otherwise a single level.</param>
	public static TextureData FromRgba8(int width, int height, ReadOnlySpan<byte> rgba, TextureFormat format, bool generateMips = true) =>
		FromTexels(TextureDescriptor.Flat(width, height, format, generateMips), rgba, nameof(rgba));

	/// <summary>
	/// Build an HDR <see cref="TextureData"/> from tightly packed RGBA16F (half-float) texels — the source format
	/// for an image-based-lighting environment / equirectangular map. A single mip level only: HDR sources don't
	/// ship a mip chain (the IBL prefilter generates the roughness mips on the GPU). The half data is stored verbatim as
	/// bytes (8 per texel); the backend's texture store maps
	/// <see cref="TextureFormat.Rgba16F"/> to its native half-float format and uploads the level unchanged.
	/// </summary>
	/// <param name="width">Image width in texels (positive).</param>
	/// <param name="height">Image height in texels (positive).</param>
	/// <param name="rgba">Row-major RGBA16F texels (4 halves per texel); length must equal <c>width*height*4</c>.</param>
	public static TextureData FromRgba16F(int width, int height, ReadOnlySpan<Half> rgba) =>
		FromTexels(TextureDescriptor.Flat(width, height, TextureFormat.Rgba16F), MemoryMarshal.AsBytes(rgba), nameof(rgba));

	/// <summary>
	/// Build a cube-map <see cref="TextureData"/> from six square faces, optionally generating each face's mip
	/// chain. <paramref name="faces"/> holds the six faces concatenated in the standard cube order
	/// (+X, −X, +Y, −Y, +Z, −Z), each <paramref name="size"/>×<paramref name="size"/> tightly packed RGBA8. Each face is
	/// mipped independently with the same deterministic (gamma-correct) box filter as <see cref="FromRgba8"/>.
	/// </summary>
	/// <param name="size">Face edge length in texels (positive); a cube face is square.</param>
	/// <param name="faces">Six concatenated faces, each <c>size*size*4</c> RGBA8 bytes; length must equal <c>6*size*size*4</c>.</param>
	/// <param name="format">The pixel encoding (shared by all faces).</param>
	/// <param name="generateMips">When true (default), mip each face down to 1×1; otherwise one level per face.</param>
	public static TextureData FromCubeFaces(int size, ReadOnlySpan<byte> faces, TextureFormat format, bool generateMips = true) =>
		FromTexels(TextureDescriptor.Cube(size, format, generateMips), faces, nameof(faces));

	/// <summary>
	/// Build an array from images of one size, each its own layer, in order: <c>layers[3]</c> is what a shader reads at layer
	/// 3. Each image keeps the mip levels it came with, so make them with the same <c>generateMips</c>; their texels are
	/// shared with the array rather than copied.
	/// </summary>
	/// <param name="layers">The images: flat, and alike in size, format and mips. An image that differs is refused by its index.</param>
	public static TextureData FromLayers(IReadOnlyList<TextureData> layers)
	{
		ArgumentNullException.ThrowIfNull(layers);
		if (layers.Count == 0)
			throw new ArgumentException("An array has at least one layer.", nameof(layers));

		var first = layers[0].Descriptor;
		var levels = new List<MipLevel>(layers.Count * first.MipLevels);
		for (var i = 0; i < layers.Count; i++)
		{
			var layer = layers[i].Descriptor;
			if (layer.Shape != TextureShape.Flat)
				throw new ArgumentException($"Layer {i} is {layer}; an array's layers are flat images.", nameof(layers));
			if (layer != first)
			{
				throw new ArgumentException(
					$"Layer {i} is {Describe(layer)} and layer 0 is {Describe(first)}. Every layer of an array has the same size, " +
					"format and mips; pictures of many sizes go on a sheet, or into one array for each size.", nameof(layers));
			}
			levels.AddRange(layers[i].Levels);
		}
		return new TextureData(TextureDescriptor.Array(first.Width, first.Height, layers.Count, first.Format, mips: first.MipLevels > 1), levels);

		static string Describe(in TextureDescriptor image) => $"{image.Width}×{image.Height} {image.Format} with {image.MipLevels} mip level(s)";
	}

	/// <summary>
	/// Cut a sheet of equal cells into an array, a cell to a layer: left to right, then down, so the cell at column 2 of row 1
	/// on a sheet ten across is layer 12. On a sheet a tile's neighbours are a texel away, so filtering and mips bleed them
	/// in and a tile can't repeat; as layers they never touch.
	/// </summary>
	/// <param name="sheet">The sheet, a flat image. Only its largest level is read, so load it without mips.</param>
	/// <param name="cellWidth">Width of a cell in texels.</param>
	/// <param name="cellHeight">Height of a cell in texels.</param>
	/// <param name="margin">Texels around the whole sheet, on every side, that belong to no cell.</param>
	/// <param name="spacing">Texels between one cell and the next.</param>
	/// <param name="count">How many cells to take, for a sheet whose last row isn't full; all of them if null.</param>
	/// <param name="generateMips">When true (default), give each layer its own mips, down to 1×1.</param>
	/// <exception cref="ArgumentException">The cells don't fit the sheet exactly, which is what a wrong cell size, margin or
	/// spacing looks like.</exception>
	public static TextureData FromSheet(TextureData sheet, int cellWidth, int cellHeight, int margin = 0, int spacing = 0, int? count = null, bool generateMips = true)
	{
		ArgumentNullException.ThrowIfNull(sheet);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellWidth);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellHeight);
		ArgumentOutOfRangeException.ThrowIfNegative(margin);
		ArgumentOutOfRangeException.ThrowIfNegative(spacing);
		if (sheet.Descriptor.Shape != TextureShape.Flat)
			throw new ArgumentException($"A sheet is one flat image; this is {sheet.Descriptor}.", nameof(sheet));

		var columns = CellsAlong(sheet.Width, cellWidth, "wide");
		var rows = CellsAlong(sheet.Height, cellHeight, "high");
		var taken = count ?? columns * rows;
		if (taken <= 0 || taken > columns * rows)
			throw new ArgumentOutOfRangeException(nameof(count), count, $"The sheet has {columns * rows} cells, {columns} across and {rows} down.");

		var descriptor = TextureDescriptor.Array(cellWidth, cellHeight, taken, sheet.Format, generateMips);
		var levels = new List<MipLevel>(taken * descriptor.MipLevels);
		var texel = sheet.Format.BytesPerTexel;
		var pixels = sheet.Levels[0].Pixels;
		for (var i = 0; i < taken; i++)
		{
			var left = margin + i % columns * (cellWidth + spacing);
			var top = margin + i / columns * (cellHeight + spacing);
			var cell = new byte[cellWidth * cellHeight * texel];
			for (var y = 0; y < cellHeight; y++)
				pixels.AsSpan(((top + y) * sheet.Width + left) * texel, cellWidth * texel).CopyTo(cell.AsSpan(y * cellWidth * texel));
			AddChain(levels, descriptor, cell);
		}
		return new TextureData(descriptor, levels);

		int CellsAlong(int side, int cell, string way)
		{
			// n cells take n * cell + (n - 1) * spacing
			var inside = (long)side - 2L * margin + spacing;
			var step = (long)cell + spacing;
			if (inside < step || inside % step != 0)
			{
				throw new ArgumentException(
					$"Cells {cell} {way}, with a margin of {margin} and {spacing} between them, don't fit a sheet {side} {way} exactly. " +
					"Check the cell size, margin and spacing against the picture, or crop what is left over.", nameof(sheet));
			}
			return (int)(inside / step);
		}
	}

	/// <summary>
	/// Build a volume from tightly packed texels: a slice at a time from the front, each slice row by row, so the texel at
	/// (x, y, z) is number <c>(z * height + y) * width + x</c>.
	/// </summary>
	/// <param name="width">Width in texels (positive).</param>
	/// <param name="height">Height in texels (positive).</param>
	/// <param name="depth">Depth in texels (positive).</param>
	/// <param name="texels">The texels in <paramref name="format"/>'s own encoding; for <see cref="TextureFormat.Rgba16F"/>,
	/// <c>MemoryMarshal.AsBytes</c> of four halves each.</param>
	/// <param name="format">The pixel encoding.</param>
	/// <param name="generateMips">Whether to make smaller levels, each half as wide, high and deep. Off unless asked for: a
	/// table that is looked up (colour grading) must not have them. See <see cref="TextureDescriptor.Volume"/>.</param>
	public static TextureData FromVolume(int width, int height, int depth, ReadOnlySpan<byte> texels, TextureFormat format, bool generateMips = false) =>
		FromTexels(TextureDescriptor.Volume(width, height, depth, format, generateMips), texels, nameof(texels));

	// The largest level of every layer, one after the other, copied, with whatever levels the descriptor has below them
	private static TextureData FromTexels(in TextureDescriptor descriptor, ReadOnlySpan<byte> texels, string parameter)
	{
		var image = (long)descriptor.Width * descriptor.Height * descriptor.Depth * descriptor.Format.BytesPerTexel;
		if (texels.Length != image * descriptor.Layers)
			throw new ArgumentException($"Expected {image * descriptor.Layers} bytes of {descriptor.Format} for {descriptor}, got {texels.Length}.", parameter);

		var levels = new List<MipLevel>(descriptor.Layers * descriptor.MipLevels);
		for (var layer = 0; layer < descriptor.Layers; layer++)
			AddChain(levels, descriptor, texels.Slice(layer * (int)image, (int)image).ToArray());
		return new TextureData(descriptor, levels);
	}

	// One layer's levels: the largest as given, and each of the rest made from the one above it
	private static void AddChain(List<MipLevel> levels, in TextureDescriptor descriptor, byte[] largest)
	{
		levels.Add(new MipLevel(descriptor.Width, descriptor.Height, largest, descriptor.Depth));
		for (var mip = 1; mip < descriptor.MipLevels; mip++)
		{
			var (width, height, depth) = descriptor.SizeAt(mip);
			var pixels = new byte[width * height * depth * descriptor.Format.BytesPerTexel];
			MipFilter.Halve(descriptor.Format, descriptor.SizeAt(mip - 1), levels[^1].Pixels, pixels);
			levels.Add(new MipLevel(width, height, pixels, depth));
		}
	}
}
