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
	private const int MaxName = 31; // without the version flag for longer ones, which older readers refuse

	// Names a reader expects to say how the file is laid out: it refuses a text there, or takes it for the layout.
	private static readonly string[] LayoutNames = ["chunkCount", "tiles", "type", "version"];

	// The file's channels, in the order the format requires: sorted by name. Each is an index into an RGBA pixel.
	private static readonly (string Name, int Component)[] Channels = [("A", 3), ("B", 2), ("G", 1), ("R", 0)];

	/// <summary>Writes an RGBA half-float image to <paramref name="path"/>.</summary>
	/// <param name="path">The file to write.</param>
	/// <param name="width">The image's width in pixels.</param>
	/// <param name="height">The image's height in pixels.</param>
	/// <param name="rgba">Four values a pixel, red first, row by row from the top, linear.</param>
	/// <param name="whiteLuminance">The luminance, in nits, of RGB (1, 1, 1): 80 for scRGB.</param>
	/// <param name="texts">Any text to keep in the file, each a string attribute named by its keyword.</param>
	/// <exception cref="ArgumentException">A text's keyword is one an OpenEXR file can't hold, or is already taken.</exception>
	public static void WriteRgba(string path, int width, int height, ReadOnlySpan<Half> rgba, float whiteLuminance, params ReadOnlySpan<ImageText> texts)
	{
		var (header, chunks) = Encode(width, height, rgba, whiteLuminance, texts); // before the file is made, which empties one already there
		using var stream = File.Create(path);
		Write(stream, header, chunks);
	}

	/// <summary>Encodes an RGBA half-float image to <paramref name="stream"/>: the filesystem-free path.</summary>
	/// <param name="stream">Where the file's bytes go.</param>
	/// <param name="width">The image's width in pixels.</param>
	/// <param name="height">The image's height in pixels.</param>
	/// <param name="rgba">Four values a pixel, red first, row by row from the top, linear.</param>
	/// <param name="whiteLuminance">The luminance, in nits, of RGB (1, 1, 1): 80 for scRGB.</param>
	/// <param name="texts">Any text to keep in the file, each a string attribute named by its keyword.</param>
	/// <exception cref="ArgumentException">A text's keyword is one an OpenEXR file can't hold, or is already taken.</exception>
	public static void WriteRgba(Stream stream, int width, int height, ReadOnlySpan<Half> rgba, float whiteLuminance, params ReadOnlySpan<ImageText> texts)
	{
		var (header, chunks) = Encode(width, height, rgba, whiteLuminance, texts);
		Write(stream, header, chunks);
	}

	private static (byte[] Header, byte[][] Chunks) Encode(int width, int height, ReadOnlySpan<Half> rgba, float whiteLuminance, ReadOnlySpan<ImageText> texts)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
		if (rgba.Length != width * height * 4)
			throw new ArgumentException($"An {width}x{height} RGBA image is {width * height * 4} values; got {rgba.Length}.", nameof(rgba));

		var header = Header(width, height, whiteLuminance, texts);
		var blocks = (height + LinesPerBlock - 1) / LinesPerBlock;
		var chunks = new byte[blocks][];
		for (var block = 0; block < blocks; block++)
			chunks[block] = Chunk(rgba, width, height, block * LinesPerBlock);
		return (header, chunks);
	}

	private static void Write(Stream stream, byte[] header, byte[][] chunks)
	{
		stream.Write(header);
		// The offset table: where each block starts, from the start of the file.
		Span<byte> offset = stackalloc byte[8];
		var at = (long)header.Length + chunks.Length * 8L;
		foreach (var chunk in chunks)
		{
			BinaryPrimitives.WriteInt64LittleEndian(offset, at);
			stream.Write(offset);
			at += chunk.Length;
		}
		foreach (var chunk in chunks)
			stream.Write(chunk);
	}

	private static byte[] Header(int width, int height, float whiteLuminance, ReadOnlySpan<ImageText> texts)
	{
		using var memory = new MemoryStream();
		using var w = new BinaryWriter(memory, Encoding.ASCII);
		var names = new HashSet<string>(StringComparer.Ordinal);
		w.Write(20000630);  // magic number
		w.Write(2);         // version 2: one part, scanlines, short names

		Attribute("channels", "chlist", body =>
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
		Attribute("compression", "compression", body => body.Write(ZipCompression));
		Attribute("dataWindow", "box2i", body => Box(body, width, height));
		Attribute("displayWindow", "box2i", body => Box(body, width, height));
		Attribute("lineOrder", "lineOrder", body => body.Write((byte)0)); // increasing y
		Attribute("pixelAspectRatio", "float", body => body.Write(1f));
		Attribute("screenWindowCenter", "v2f", body =>
		{
			body.Write(0f);
			body.Write(0f);
		});
		Attribute("screenWindowWidth", "float", body => body.Write(1f));
		// Rec. 709 / sRGB primaries and the D65 white point (x, y each): what scRGB and an sRGB display both use.
		Attribute("chromaticities", "chromaticities", body =>
		{
			foreach (var value in (ReadOnlySpan<float>)[0.64f, 0.33f, 0.30f, 0.60f, 0.15f, 0.06f, 0.3127f, 0.3290f])
				body.Write(value);
		});
		Attribute("whiteLuminance", "float", body => body.Write(whiteLuminance));
		foreach (var (keyword, text) in texts)
		{
			ArgumentNullException.ThrowIfNull(text);
			if (LayoutNames.Contains(keyword))
				throw new ArgumentException($"An OpenEXR file keeps the name '{keyword}' for how it is laid out, so no text can have it.", nameof(texts));
			Attribute(keyword, "string", body => body.Write(Encoding.UTF8.GetBytes(text)));
		}
		w.Write((byte)0);   // end of header
		w.Flush();
		return memory.ToArray();

		void Attribute(string name, string type, Action<BinaryWriter> write)
		{
			if (string.IsNullOrEmpty(name) || name.Contains('\0') || Encoding.UTF8.GetByteCount(name) > MaxName)
				throw new ArgumentException($"An OpenEXR attribute's name is 1 to {MaxName} bytes long with no null in it, and '{name}' isn't.", nameof(texts));
			if (!names.Add(name))
				throw new ArgumentException($"An OpenEXR file has one attribute of a name, and '{name}' is already taken.", nameof(texts));

			using var value = new MemoryStream();
			using (var body = new BinaryWriter(value, Encoding.ASCII, leaveOpen: true))
				write(body);
			Name(w, name);
			Name(w, type);
			w.Write((int)value.Length);
			w.Write(value.GetBuffer(), 0, (int)value.Length);
		}

		static void Box(BinaryWriter body, int width, int height)
		{
			body.Write(0);
			body.Write(0);
			body.Write(width - 1);
			body.Write(height - 1);
		}
	}

	private static void Name(BinaryWriter w, string name)
	{
		w.Write(Encoding.UTF8.GetBytes(name));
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
