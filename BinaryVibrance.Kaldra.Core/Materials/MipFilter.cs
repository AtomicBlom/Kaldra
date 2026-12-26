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
		var (from, to) = (sw * 4, dw * 4); // bytes to a row
		for (var dz = 0; dz < dd; dz++)
		{
			var (near, far) = (dz * 2 * sh, Math.Min(dz * 2 + 1, sd - 1) * sh);
			for (var dy = 0; dy < dh; dy++)
			{
				var (sy0, sy1) = (dy * 2, Math.Min(dy * 2 + 1, sh - 1));
				var near0 = s.Slice((near + sy0) * from, from);
				var near1 = s.Slice((near + sy1) * from, from);
				var row = dst.Slice((dz * dh + dy) * to, to);
				if (sd == 1)
					HalveFlatRow(near0, near1, row, srgb);
				else
					HalveDeepRow(near0, near1, s.Slice((far + sy0) * from, from), s.Slice((far + sy1) * from, from), row, srgb);
			}
		}
	}

	// One row of an image one texel deep, from the two rows it is between. A loop of its own, with what differs between the
	// encodings and the channels decided outside the arithmetic, because loading a flat texture spends its time here. The
	// three colour channels of an sRGB texture average in linear light; alpha is always linear, as is every channel of a UNORM
	// texture.
	private static void HalveFlatRow(ReadOnlySpan<byte> top, ReadOnlySpan<byte> bottom, Span<byte> row, bool srgb)
	{
		var last = top.Length - 4;
		if (srgb)
		{
			for (int d = 0, x0 = 0; d < row.Length; d += 4, x0 += 8)
			{
				var x1 = Math.Min(x0 + 4, last);
				row[d] = Light(top[x0], top[x1], bottom[x0], bottom[x1]);
				row[d + 1] = Light(top[x0 + 1], top[x1 + 1], bottom[x0 + 1], bottom[x1 + 1]);
				row[d + 2] = Light(top[x0 + 2], top[x1 + 2], bottom[x0 + 2], bottom[x1 + 2]);
				row[d + 3] = Plain(top[x0 + 3], top[x1 + 3], bottom[x0 + 3], bottom[x1 + 3]);
			}
		}
		else
		{
			for (int d = 0, x0 = 0; d < row.Length; d += 4, x0 += 8)
			{
				var x1 = Math.Min(x0 + 4, last);
				row[d] = Plain(top[x0], top[x1], bottom[x0], bottom[x1]);
				row[d + 1] = Plain(top[x0 + 1], top[x1 + 1], bottom[x0 + 1], bottom[x1 + 1]);
				row[d + 2] = Plain(top[x0 + 2], top[x1 + 2], bottom[x0 + 2], bottom[x1 + 2]);
				row[d + 3] = Plain(top[x0 + 3], top[x1 + 3], bottom[x0 + 3], bottom[x1 + 3]);
			}
		}

		static byte Light(byte a, byte b, byte c, byte d) =>
			LinearToSrgb[(SrgbToLinear[a] + SrgbToLinear[b] + SrgbToLinear[c] + SrgbToLinear[d] + 2) >> 2];
		static byte Plain(byte a, byte b, byte c, byte d) => (byte)((a + b + c + d + 2) >> 2);
	}

	// The same for a deeper image, from two rows of the nearer slice and two of the farther.
	private static void HalveDeepRow(ReadOnlySpan<byte> near0, ReadOnlySpan<byte> near1, ReadOnlySpan<byte> far0, ReadOnlySpan<byte> far1, Span<byte> row, bool srgb)
	{
		var last = near0.Length - 4;
		for (int d = 0, x0 = 0; d < row.Length; d += 4, x0 += 8)
		{
			var x1 = Math.Min(x0 + 4, last);
			for (var c = 0; c < 4; c++)
			{
				var isEncoded = srgb && c < 3;
				var average = (Four(near0, near1, x0 + c, x1 + c, isEncoded) + Four(far0, far1, x0 + c, x1 + c, isEncoded) + 4) >> 3;
				row[d + c] = isEncoded ? LinearToSrgb[average] : (byte)average;
			}
		}

		static int Four(ReadOnlySpan<byte> row0, ReadOnlySpan<byte> row1, int x0, int x1, bool isEncoded) => isEncoded
			? SrgbToLinear[row0[x0]] + SrgbToLinear[row0[x1]] + SrgbToLinear[row1[x0]] + SrgbToLinear[row1[x1]]
			: row0[x0] + row0[x1] + row1[x0] + row1[x1];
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
