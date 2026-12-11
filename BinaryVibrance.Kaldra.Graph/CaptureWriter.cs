namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Writes a captured frame, as a backend copied it out of its present target, to the file its path names: an 8-bit PNG,
/// or a half-float OpenEXR file when the path ends in <c>.exr</c>. An HDR frame keeps its values above 1 only in an EXR;
/// an SDR frame written as an EXR is decoded from sRGB to linear, so either kind of frame reads the same way there.
/// Shared by every backend, which each only copy the pixels out.
/// </summary>
public static class CaptureWriter
{
	/// <summary>The luminance of scRGB's 1.0, in nits; what an EXR capture records as its white.</summary>
	public const float ScRgbWhiteNits = 80f;

	private static readonly float[] SrgbToLinear = BuildSrgbTable();

	/// <summary>Whether <paramref name="path"/> asks for an OpenEXR capture rather than a PNG.</summary>
	public static bool IsExr(string path) => path.EndsWith(".exr", StringComparison.OrdinalIgnoreCase);

	/// <summary>Whether a frame laid out as <paramref name="layout"/> can be written to <paramref name="path"/>.</summary>
	public static bool CanWrite(CaptureLayout layout, string path) => layout != CaptureLayout.Rgba16Float || IsExr(path);

	/// <summary>The bytes one pixel takes in <paramref name="layout"/>.</summary>
	public static int BytesPerPixel(CaptureLayout layout) => layout == CaptureLayout.Rgba16Float ? 8 : 4;

	/// <summary>Writes a copied-out frame to <paramref name="path"/>, as PNG or EXR by its extension.</summary>
	/// <param name="path">The file to write.</param>
	/// <param name="layout">How the pixels lie in <paramref name="pixels"/>.</param>
	/// <param name="width">The frame's width in pixels.</param>
	/// <param name="height">The frame's height in pixels.</param>
	/// <param name="pixels">The rows, top first, each <paramref name="rowPitch"/> bytes apart.</param>
	/// <param name="rowPitch">The bytes from one row's start to the next's (at least a row's pixels).</param>
	public static void Write(string path, CaptureLayout layout, int width, int height, ReadOnlySpan<byte> pixels, int rowPitch)
	{
		using var stream = File.Create(path);
		Write(stream, IsExr(path), layout, width, height, pixels, rowPitch);
	}

	/// <summary>Encodes a copied-out frame to <paramref name="stream"/>: the filesystem-free path.</summary>
	/// <param name="stream">Where the file's bytes go.</param>
	/// <param name="exr">Whether to write OpenEXR rather than PNG.</param>
	/// <param name="layout">How the pixels lie in <paramref name="pixels"/>.</param>
	/// <param name="width">The frame's width in pixels.</param>
	/// <param name="height">The frame's height in pixels.</param>
	/// <param name="pixels">The rows, top first, each <paramref name="rowPitch"/> bytes apart.</param>
	/// <param name="rowPitch">The bytes from one row's start to the next's (at least a row's pixels).</param>
	public static void Write(Stream stream, bool exr, CaptureLayout layout, int width, int height, ReadOnlySpan<byte> pixels, int rowPitch)
	{
		if (rowPitch < width * BytesPerPixel(layout) || pixels.Length < (long)rowPitch * (height - 1) + width * BytesPerPixel(layout))
			throw new ArgumentException($"{width}x{height} pixels of {layout} at a row pitch of {rowPitch} don't fit in {pixels.Length} bytes.", nameof(pixels));
		if (exr)
			ExrWriter.WriteRgba(stream, width, height, ToHalfRgba(layout, width, height, pixels, rowPitch), ScRgbWhiteNits);
		else if (layout == CaptureLayout.Rgba16Float)
			throw new InvalidOperationException("An HDR frame (half floats, values above 1) can't be written to an 8-bit PNG; capture it to a .exr path.");
		else
			PngWriter.WriteRgba(stream, width, height, ToRgba8(layout, width, height, pixels, rowPitch));
	}

	private static byte[] ToRgba8(CaptureLayout layout, int width, int height, ReadOnlySpan<byte> pixels, int rowPitch)
	{
		var swap = layout == CaptureLayout.Bgra8;
		var rgba = new byte[width * height * 4];
		for (var y = 0; y < height; y++)
		{
			var row = pixels.Slice(y * rowPitch, width * 4);
			var o = y * width * 4;
			for (var x = 0; x < width * 4; x += 4)
			{
				rgba[o + x] = row[swap ? x + 2 : x];
				rgba[o + x + 1] = row[x + 1];
				rgba[o + x + 2] = row[swap ? x : x + 2];
				rgba[o + x + 3] = row[x + 3];
			}
		}
		return rgba;
	}

	private static Half[] ToHalfRgba(CaptureLayout layout, int width, int height, ReadOnlySpan<byte> pixels, int rowPitch)
	{
		var rgba = new Half[width * height * 4];
		for (var y = 0; y < height; y++)
		{
			var o = y * width * 4;
			if (layout == CaptureLayout.Rgba16Float)
			{
				var row = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(pixels.Slice(y * rowPitch, width * 8));
				row.CopyTo(rgba.AsSpan(o));
				continue;
			}

			var swap = layout == CaptureLayout.Bgra8;
			var bytes = pixels.Slice(y * rowPitch, width * 4);
			for (var x = 0; x < width * 4; x += 4)
			{
				rgba[o + x] = (Half)SrgbToLinear[bytes[swap ? x + 2 : x]];
				rgba[o + x + 1] = (Half)SrgbToLinear[bytes[x + 1]];
				rgba[o + x + 2] = (Half)SrgbToLinear[bytes[swap ? x : x + 2]];
				rgba[o + x + 3] = (Half)(bytes[x + 3] / 255f);
			}
		}
		return rgba;
	}

	private static float[] BuildSrgbTable()
	{
		var table = new float[256];
		for (var i = 0; i < table.Length; i++)
		{
			var c = i / 255f;
			table[i] = c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
		}
		return table;
	}
}
