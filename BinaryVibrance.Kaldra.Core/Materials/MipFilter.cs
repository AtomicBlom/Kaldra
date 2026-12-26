using System.Runtime.InteropServices;

namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// Makes each level of a mip chain from the one above it, on the CPU, by averaging every two texels along each side into
/// one. It is the only filter Kaldra's mips are made by, whether a texture is created whole
/// (<see cref="TextureData"/>) or updated afterwards, so every backend holds the same bytes and a layer written into a
/// blank array is the layer that creating the array whole would have given.
/// </summary>
public static class MipFilter
{
	/// <summary>
	/// Halve an image. An sRGB colour texture (<see cref="TextureFormat.Rgba8Srgb"/>) must be averaged in <em>linear</em>
	/// light — decode each colour channel to linear, average, re-encode — or the mips darken (the classic
	/// gamma-incorrect-mipmap artefact); alpha is always linear, as are all channels of the other formats. The averaging of
	/// the 8-bit formats is integer arithmetic over precomputed transfer tables. At an odd edge, or along a side that is
	/// already one texel, the last texel is averaged with itself.
	/// </summary>
	/// <param name="format">The texels' encoding.</param>
	/// <param name="size">The size of <paramref name="source"/>: four texels are averaged in an image one texel deep, eight in a deeper one.</param>
	/// <param name="source">The image to halve, tightly packed.</param>
	/// <param name="destination">
	/// Receives the halved image, tightly packed. It may be the start of <paramref name="source"/> itself, to go down a chain
	/// in one buffer: a texel is written only once everything it and those before it are made from has been read.
	/// </param>
	/// <returns>How many bytes were written.</returns>
	public static int Halve(TextureFormat format, (int Width, int Height, int Depth) size, ReadOnlySpan<byte> source, Span<byte> destination)
	{
		switch (format)
		{
			case TextureFormat.Rgba8Srgb:
			case TextureFormat.Rgba8Unorm:
				HalveBytes(size, source, destination, srgb: format == TextureFormat.Rgba8Srgb);
				break;
			case TextureFormat.Rgba16F:
				HalveHalves(size, MemoryMarshal.Cast<byte, Half>(source), MemoryMarshal.Cast<byte, Half>(destination));
				break;
			default:
				throw new NotSupportedException($"The mips of a {format} texture can't be made: there is no filter for its texels.");
		}
		return Smaller(size.Width) * Smaller(size.Height) * Smaller(size.Depth) * format.BytesPerTexel;
	}

	private static int Smaller(int side) => Math.Max(1, side >> 1);

	private static void HalveBytes((int Width, int Height, int Depth) size, ReadOnlySpan<byte> s, Span<byte> dst, bool srgb)
	{
		var (sw, sh, sd) = size;
		var (dw, dh, dd) = (Smaller(sw), Smaller(sh), Smaller(sd));
		var isDeep = sd > 1;
		var d = 0;
		for (var dz = 0; dz < dd; dz++)
		{
			var (near, far) = (dz * 2 * sh, Math.Min(dz * 2 + 1, sd - 1) * sh);
			for (var dy = 0; dy < dh; dy++)
			{
				var (sy0, sy1) = (dy * 2, Math.Min(dy * 2 + 1, sh - 1));
				var (near0, near1, far0, far1) = ((near + sy0) * sw, (near + sy1) * sw, (far + sy0) * sw, (far + sy1) * sw);
				for (var dx = 0; dx < dw; dx++)
				{
					var (sx0, sx1) = (dx * 2, Math.Min(dx * 2 + 1, sw - 1));
					for (var c = 0; c < 4; c++, d++)
					{
						// The three colour channels of an sRGB texture average in linear light; alpha (c == 3) is
						// always linear, as is every channel of a UNORM texture
						var isEncoded = srgb && c < 3;
						var sum = Four(s, near0, near1, sx0, sx1, c, isEncoded);
						var average = isDeep
							? (sum + Four(s, far0, far1, sx0, sx1, c, isEncoded) + 4) >> 3
							: (sum + 2) >> 2;
						dst[d] = isEncoded ? LinearToSrgb[average] : (byte)average;
					}
				}
			}
		}

		// Channel c of the four texels where two rows cross two columns, added up
		static int Four(ReadOnlySpan<byte> s, int row0, int row1, int x0, int x1, int c, bool isEncoded)
		{
			var (a, b) = (s[(row0 + x0) * 4 + c], s[(row0 + x1) * 4 + c]);
			var (e, f) = (s[(row1 + x0) * 4 + c], s[(row1 + x1) * 4 + c]);
			return isEncoded ? SrgbToLinear[a] + SrgbToLinear[b] + SrgbToLinear[e] + SrgbToLinear[f] : a + b + e + f;
		}
	}

	private static void HalveHalves((int Width, int Height, int Depth) size, ReadOnlySpan<Half> s, Span<Half> dst)
	{
		var (sw, sh, sd) = size;
		var (dw, dh, dd) = (Smaller(sw), Smaller(sh), Smaller(sd));
		var d = 0;
		for (var dz = 0; dz < dd; dz++)
		{
			var (near, far) = (dz * 2 * sh, Math.Min(dz * 2 + 1, sd - 1) * sh);
			for (var dy = 0; dy < dh; dy++)
			{
				var (sy0, sy1) = (dy * 2, Math.Min(dy * 2 + 1, sh - 1));
				var (near0, near1, far0, far1) = ((near + sy0) * sw, (near + sy1) * sw, (far + sy0) * sw, (far + sy1) * sw);
				for (var dx = 0; dx < dw; dx++)
				{
					var (sx0, sx1) = (dx * 2, Math.Min(dx * 2 + 1, sw - 1));
					for (var c = 0; c < 4; c++, d++)
						dst[d] = (Half)((Four(s, near0, near1, sx0, sx1, c) + Four(s, far0, far1, sx0, sx1, c)) * 0.125f);
				}
			}
		}

		static float Four(ReadOnlySpan<Half> s, int row0, int row1, int x0, int x1, int c) =>
			(float)s[(row0 + x0) * 4 + c] + (float)s[(row0 + x1) * 4 + c] + (float)s[(row1 + x0) * 4 + c] + (float)s[(row1 + x1) * 4 + c];
	}

	// sRGB transfer-function tables for gamma-correct mip averaging, built once. SrgbToLinear maps an 8-bit sRGB
	// code to a 16-bit linear value; LinearToSrgb is its exact nearest-inverse (encode a linear value to the
	// closest sRGB code), so a value that is decoded and re-encoded unchanged round-trips exactly — a solid
	// colour is preserved through every mip. Integer-valued so the per-mip averaging stays exact.
	private static readonly ushort[] SrgbToLinear = BuildSrgbToLinear();
	private static readonly byte[] LinearToSrgb = BuildLinearToSrgb(SrgbToLinear);

	private static ushort[] BuildSrgbToLinear()
	{
		var table = new ushort[256];
		for (var i = 0; i < 256; i++)
		{
			var s = i / 255.0;
			var linear = s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
			table[i] = (ushort)Math.Clamp((int)Math.Round(linear * 65535.0), 0, 65535);
		}
		return table;
	}

	private static byte[] BuildLinearToSrgb(ushort[] srgbToLinear)
	{
		// Nearest-inverse of the forward table. srgbToLinear is strictly increasing, so a single advancing
		// pointer finds, for each 16-bit linear value, the sRGB code whose linear value is closest.
		var table = new byte[65536];
		var code = 0;
		for (var linear = 0; linear < 65536; linear++)
		{
			while (code < 255 && Math.Abs(srgbToLinear[code + 1] - linear) < Math.Abs(srgbToLinear[code] - linear))
				code++;
			table[linear] = (byte)code;
		}
		return table;
	}
}
