using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Minimal, dependency-free OpenEXR encoder for HDR framebuffer captures: one part, scanlines, four half-float channels
/// (A, B, G, R), ZIP-compressed in blocks of 16 lines with the built-in <see cref="ZLibStream"/>. The values are written as
/// given, linear, tagged with Rec. 709 chromaticities and the luminance of 1.0 so a viewer shows them at the brightness
/// they were rendered for. Pure CPU work over a span, so it is shared by every backend rather than copied into each.
/// </summary>
public static class ExrWriter
{
	/// <summary>The scanlines in one ZIP-compressed block: the block height the format fixes for that compression.</summary>
	public const int LinesPerBlock = 16;

	private const int HalfType = 1;
	private const byte ZipCompression = 3;

	// The file's channels, in the order the format requires: sorted by name. Each is an index into an RGBA pixel.
	private static readonly (string Name, int Component)[] Channels = [("A", 3), ("B", 2), ("G", 1), ("R", 0)];

	/// <summary>Writes an RGBA half-float image to <paramref name="path"/>.</summary>
	/// <param name="path">The file to write.</param>
	/// <param name="width">The image's width in pixels.</param>
	/// <param name="height">The image's height in pixels.</param>
	/// <param name="rgba">Four values a pixel, red first, row by row from the top, linear.</param>
	/// <param name="whiteLuminance">The luminance, in nits, of RGB (1, 1, 1): 80 for scRGB.</param>
	public static void WriteRgba(string path, int width, int height, ReadOnlySpan<Half> rgba, float whiteLuminance)
	{
		using var stream = File.Create(path);
		WriteRgba(stream, width, height, rgba, whiteLuminance);
	}

	/// <summary>Encodes an RGBA half-float image to <paramref name="stream"/>: the filesystem-free path.</summary>
	/// <param name="stream">Where the file's bytes go.</param>
	/// <param name="width">The image's width in pixels.</param>
	/// <param name="height">The image's height in pixels.</param>
	/// <param name="rgba">Four values a pixel, red first, row by row from the top, linear.</param>
	/// <param name="whiteLuminance">The luminance, in nits, of RGB (1, 1, 1): 80 for scRGB.</param>
	public static void WriteRgba(Stream stream, int width, int height, ReadOnlySpan<Half> rgba, float whiteLuminance)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
		if (rgba.Length != width * height * 4)
			throw new ArgumentException($"An {width}x{height} RGBA image is {width * height * 4} values; got {rgba.Length}.", nameof(rgba));

		var header = Header(width, height, whiteLuminance);
		var blocks = (height + LinesPerBlock - 1) / LinesPerBlock;
		var chunks = new byte[blocks][];
		for (var block = 0; block < blocks; block++)
			chunks[block] = Chunk(rgba, width, height, block * LinesPerBlock);

		stream.Write(header);
		// The offset table: where each block starts, from the start of the file.
		Span<byte> offset = stackalloc byte[8];
		var at = (long)header.Length + blocks * 8L;
		foreach (var chunk in chunks)
		{
			BinaryPrimitives.WriteInt64LittleEndian(offset, at);
			stream.Write(offset);
			at += chunk.Length;
		}
		foreach (var chunk in chunks)
			stream.Write(chunk);
	}

	private static byte[] Header(int width, int height, float whiteLuminance)
	{
		using var memory = new MemoryStream();
		using var w = new BinaryWriter(memory, Encoding.ASCII);
		w.Write(20000630);  // magic number
		w.Write(2);         // version 2: one part, scanlines, short names

		Attribute(w, "channels", "chlist", body =>
		{
			foreach (var (name, _) in Channels)
			{
				Name(body, name);
				body.Write(HalfType);
				body.Write(0);  // pLinear (one byte) and three reserved bytes
				body.Write(1);  // x sampling
				body.Write(1);  // y sampling
			}
			body.Write((byte)0);
		});
		Attribute(w, "compression", "compression", body => body.Write(ZipCompression));
		Attribute(w, "dataWindow", "box2i", body => Box(body, width, height));
		Attribute(w, "displayWindow", "box2i", body => Box(body, width, height));
		Attribute(w, "lineOrder", "lineOrder", body => body.Write((byte)0)); // increasing y
		Attribute(w, "pixelAspectRatio", "float", body => body.Write(1f));
		Attribute(w, "screenWindowCenter", "v2f", body =>
		{
			body.Write(0f);
			body.Write(0f);
		});
		Attribute(w, "screenWindowWidth", "float", body => body.Write(1f));
		// Rec. 709 / sRGB primaries and the D65 white point (x, y each): what scRGB and an sRGB display both use.
		Attribute(w, "chromaticities", "chromaticities", body =>
		{
			foreach (var value in (ReadOnlySpan<float>)[0.64f, 0.33f, 0.30f, 0.60f, 0.15f, 0.06f, 0.3127f, 0.3290f])
				body.Write(value);
		});
		Attribute(w, "whiteLuminance", "float", body => body.Write(whiteLuminance));
		w.Write((byte)0);   // end of header
		w.Flush();
		return memory.ToArray();

		static void Box(BinaryWriter body, int width, int height)
		{
			body.Write(0);
			body.Write(0);
			body.Write(width - 1);
			body.Write(height - 1);
		}
	}

	private static void Attribute(BinaryWriter w, string name, string type, Action<BinaryWriter> write)
	{
		using var memory = new MemoryStream();
		using (var body = new BinaryWriter(memory, Encoding.ASCII, leaveOpen: true))
			write(body);
		Name(w, name);
		Name(w, type);
		w.Write((int)memory.Length);
		w.Write(memory.GetBuffer(), 0, (int)memory.Length);
	}

	private static void Name(BinaryWriter w, string name)
	{
		w.Write(Encoding.ASCII.GetBytes(name));
		w.Write((byte)0);
	}

	// One block: its first line, its size, and its lines (each line all of one channel, then the next), compressed when
	// that makes it smaller.
	private static byte[] Chunk(ReadOnlySpan<Half> rgba, int width, int height, int firstLine)
	{
		var lines = Math.Min(LinesPerBlock, height - firstLine);
		var raw = new byte[lines * width * Channels.Length * 2];
		var o = 0;
		for (var y = firstLine; y < firstLine + lines; y++)
		{
			var row = rgba.Slice(y * width * 4, width * 4);
			foreach (var (_, component) in Channels)
			{
				for (var x = 0; x < width; x++)
				{
					BinaryPrimitives.WriteHalfLittleEndian(raw.AsSpan(o), row[x * 4 + component]);
					o += 2;
				}
			}
		}

		var packed = Zip(raw);
		var data = packed.Length < raw.Length ? packed : raw;
		var chunk = new byte[8 + data.Length];
		BinaryPrimitives.WriteInt32LittleEndian(chunk, firstLine);
		BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4), data.Length);
		data.CopyTo(chunk, 8);
		return chunk;
	}

	// The format's ZIP compression: the bytes split into evens then odds (so a half's high bytes sit together), each
	// stored as its difference from the one before, then deflated with a zlib wrapper.
	private static byte[] Zip(byte[] raw)
	{
		var split = new byte[raw.Length];
		var even = 0;
		var odd = (raw.Length + 1) / 2;
		for (var i = 0; i < raw.Length; i++)
		{
			if ((i & 1) == 0)
				split[even++] = raw[i];
			else
				split[odd++] = raw[i];
		}

		var previous = (int)split[0];
		for (var i = 1; i < split.Length; i++)
		{
			var current = (int)split[i];
			split[i] = (byte)(current - previous + 128 + 256);
			previous = current;
		}

		using var memory = new MemoryStream();
		using (var zlib = new ZLibStream(memory, CompressionLevel.Optimal, leaveOpen: true))
			zlib.Write(split);
		return memory.ToArray();
	}
}
