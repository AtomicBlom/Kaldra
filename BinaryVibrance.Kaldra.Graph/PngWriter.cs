using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Minimal, dependency-free PNG encoder (8-bit RGBA) for framebuffer captures, with any text the app wants kept in the
/// file. Uses the built-in <see cref="ZLibStream"/> for the IDAT zlib stream and a hand-rolled CRC-32 — no image library
/// needed. Not optimized (filter type 0 on every scanline); fine for validation grabs. Pure CPU work over a byte span, so
/// it is shared by every backend rather than copied into each.
/// </summary>
public static class PngWriter
{
	private const int MaxKeyword = 79;

	private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
	private static readonly uint[] CrcTable = BuildCrcTable();

	/// <summary>Encode an 8-bit RGBA image to the file at <paramref name="path"/>.</summary>
	/// <exception cref="ArgumentException">A text's keyword or text is one a PNG can't hold.</exception>
	public static void WriteRgba(string path, int width, int height, ReadOnlySpan<byte> rgba, params ReadOnlySpan<ImageText> texts)
	{
		Validate(texts); // before the file is made, which empties one already there
		using var stream = File.Create(path);
		WriteRgba(stream, width, height, rgba, texts);
	}

	/// <summary>Encode an 8-bit RGBA image to <paramref name="stream"/> — the filesystem-free path (a browser
	/// capture encodes into a <see cref="MemoryStream"/> before handing the bytes to JS).</summary>
	/// <exception cref="ArgumentException">A text's keyword or text is one a PNG can't hold.</exception>
	public static void WriteRgba(Stream stream, int width, int height, ReadOnlySpan<byte> rgba, params ReadOnlySpan<ImageText> texts)
	{
		Validate(texts);

		stream.Write(Signature);

		Span<byte> ihdr = stackalloc byte[13];
		BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
		BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
		ihdr[8] = 8;  // bit depth
		ihdr[9] = 6;  // colour type: RGBA
		ihdr[10] = 0; // deflate
		ihdr[11] = 0; // filter method 0
		ihdr[12] = 0; // no interlace
		WriteChunk(stream, "IHDR"u8, ihdr);

		// Ahead of the pixels, so a tool that only wants the text needn't read past them
		foreach (ref readonly var text in texts)
			WriteText(stream, in text);

		// Raw image data: each scanline prefixed with a filter byte (0 = none).
		var stride = width * 4;
		var raw = new byte[height * (1 + stride)];
		for (var y = 0; y < height; y++)
		{
			var dst = y * (1 + stride);
			raw[dst] = 0;
			rgba.Slice(y * stride, stride).CopyTo(raw.AsSpan(dst + 1));
		}

		using var compressed = new MemoryStream();
		using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
			zlib.Write(raw, 0, raw.Length);
		WriteChunk(stream, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));

		WriteChunk(stream, "IEND"u8, []);
	}

	private static void Validate(ReadOnlySpan<ImageText> texts)
	{
		foreach (ref readonly var text in texts)
			Validate(in text);
	}

	private static void Validate(in ImageText text)
	{
		var keyword = text.Keyword;
		if (string.IsNullOrEmpty(keyword) || keyword.Length > MaxKeyword)
			throw new ArgumentException($"A PNG text's keyword is 1 to {MaxKeyword} characters long, and '{keyword}' isn't.", nameof(text));
		foreach (var c in keyword)
		{
			if (c is < ' ' or (> '~' and <= '\u00A0') or > '\u00FF')
				throw new ArgumentException($"A PNG text's keyword is printable Latin-1, and '{keyword}' isn't.", nameof(text));
		}
		if (keyword[0] == ' ' || keyword[^1] == ' ' || keyword.Contains("  ", StringComparison.Ordinal))
			throw new ArgumentException($"A PNG text's keyword has no space at either end or beside another, and '{keyword}' does.", nameof(text));
		ArgumentNullException.ThrowIfNull(text.Text);
		if (text.Text.Contains('\0'))
			throw new ArgumentException($"The PNG text '{keyword}' holds a null character, which would end it there.", nameof(text));
	}

	// Printable Latin-1 text goes in a tEXt chunk, which more tools read, and any other in an iTXt, which is UTF-8. A tEXt
	// gives no meaning to a control character but the line feed.
	private static void WriteText(Stream stream, in ImageText text)
	{
		var keyword = Encoding.Latin1.GetBytes(text.Keyword);
		var isLatin1 = true;
		foreach (var c in text.Text)
			isLatin1 &= c is '\n' or (>= ' ' and <= '~') or (>= '\u00A0' and <= '\u00FF');
		// An iTXt has more between the keyword and the text: not compressed (two bytes), then no language and no
		// translated keyword, each an empty string with its null
		ReadOnlySpan<byte> separator = isLatin1 ? [0] : [0, 0, 0, 0, 0];
		byte[] data = [.. keyword, .. separator, .. (isLatin1 ? Encoding.Latin1 : Encoding.UTF8).GetBytes(text.Text)];
		WriteChunk(stream, isLatin1 ? "tEXt"u8 : "iTXt"u8, data);
	}

	private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
	{
		Span<byte> length = stackalloc byte[4];
		BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
		stream.Write(length);
		stream.Write(type);
		stream.Write(data);

		Span<byte> crc = stackalloc byte[4];
		BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(type, data));
		stream.Write(crc);
	}

	private static uint Crc32(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
	{
		var c = 0xFFFFFFFFu;
		foreach (var x in a)
			c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
		foreach (var x in b)
			c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
		return c ^ 0xFFFFFFFFu;
	}

	private static uint[] BuildCrcTable()
	{
		var table = new uint[256];
		for (uint n = 0; n < 256; n++)
		{
			var c = n;
			for (var k = 0; k < 8; k++)
				c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
			table[n] = c;
		}
		return table;
	}
}
