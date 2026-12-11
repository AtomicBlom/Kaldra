using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Minimal OpenEXR decoder for tests: one-part scanline files with half-float channels, uncompressed or ZIP-compressed,
/// which is what <see cref="Graph.ExrWriter"/> writes. Written from the file layout rather than from the writer, so the
/// two can disagree: walks the header's attributes by name and size, reads each block where the offset table says it is,
/// and undoes ZIP's byte split and delta step. Returns the image as RGBA floats (a missing channel reads as 0, missing
/// alpha as 1) and the header's attributes as raw bytes.
/// </summary>
internal static class ExrReader
{
	public sealed record Image(int Width, int Height, float[] Rgba, IReadOnlyDictionary<string, byte[]> Attributes)
	{
		/// <summary>One channel of one pixel: 0 red, 1 green, 2 blue, 3 alpha.</summary>
		public float At(int x, int y, int channel) => Rgba[(y * Width + x) * 4 + channel];
	}

	public static Image Read(string path) => Read(File.ReadAllBytes(path));

	public static Image Read(byte[] file)
	{
		BinaryPrimitives.ReadInt32LittleEndian(file).ShouldBe(20000630, "not an OpenEXR file");
		(file[4] & 0xFF).ShouldBe(2, "only version 2 files are read");
		((file[5] >> 1) & 1).ShouldBe(0, "tiled files are not read");

		var at = 8;
		var attributes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
		while (true)
		{
			var name = Text(file, ref at);
			if (name.Length == 0)
				break;
			_ = Text(file, ref at); // type
			var size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at));
			attributes[name] = file.AsSpan(at + 4, size).ToArray();
			at += 4 + size;
		}

		var channels = Channels(attributes["channels"]);
		var window = attributes["dataWindow"];
		var xMin = BinaryPrimitives.ReadInt32LittleEndian(window);
		var yMin = BinaryPrimitives.ReadInt32LittleEndian(window.AsSpan(4));
		var width = BinaryPrimitives.ReadInt32LittleEndian(window.AsSpan(8)) - xMin + 1;
		var height = BinaryPrimitives.ReadInt32LittleEndian(window.AsSpan(12)) - yMin + 1;
		var compression = attributes["compression"][0];
		var linesPerBlock = compression switch
		{
			0 => 1,     // none
			3 => 16,    // ZIP
			_ => throw new NotSupportedException($"Compression {compression} isn't read here."),
		};

		var rgba = new float[width * height * 4];
		for (var i = 3; i < rgba.Length; i += 4)
			rgba[i] = 1f;

		var blocks = (height + linesPerBlock - 1) / linesPerBlock;
		for (var block = 0; block < blocks; block++)
		{
			var offset = (int)BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(at + block * 8));
			var firstLine = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(offset)) - yMin;
			var size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(offset + 4));
			var lines = Math.Min(linesPerBlock, height - firstLine);
			var rawSize = lines * width * channels.Count * 2;
			var data = file.AsSpan(offset + 8, size).ToArray();
			if (size < rawSize)
				data = Unzip(data, rawSize);
			data.Length.ShouldBe(rawSize, $"block {block} is the wrong size");

			var o = 0;
			for (var line = 0; line < lines; line++)
			{
				foreach (var component in channels)
				{
					for (var x = 0; x < width; x++)
					{
						var value = (float)BinaryPrimitives.ReadHalfLittleEndian(data.AsSpan(o));
						o += 2;
						if (component >= 0)
							rgba[((firstLine + line) * width + x) * 4 + component] = value;
					}
				}
			}
		}
		return new Image(width, height, rgba, attributes);
	}

	// Each channel's place in an RGBA pixel (-1 for one that has none), in the file's order. Only half floats are read.
	private static List<int> Channels(byte[] list)
	{
		var channels = new List<int>();
		var at = 0;
		while (true)
		{
			var name = Text(list, ref at);
			if (name.Length == 0)
				return channels;
			BinaryPrimitives.ReadInt32LittleEndian(list.AsSpan(at)).ShouldBe(1, $"channel {name} isn't half float");
			at += 16; // pixel type, pLinear and reserved, x and y sampling
			channels.Add(name switch { "R" => 0, "G" => 1, "B" => 2, "A" => 3, _ => -1 });
		}
	}

	private static byte[] Unzip(byte[] packed, int rawSize)
	{
		var split = new byte[rawSize];
		using (var zlib = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress))
			zlib.ReadExactly(split);

		for (var i = 1; i < split.Length; i++)
			split[i] = (byte)(split[i - 1] + split[i] - 128);

		var raw = new byte[rawSize];
		var half = (rawSize + 1) / 2;
		for (var i = 0; i < rawSize; i++)
			raw[i] = (i & 1) == 0 ? split[i / 2] : split[half + i / 2];
		return raw;
	}

	private static string Text(byte[] bytes, ref int at)
	{
		var end = Array.IndexOf(bytes, (byte)0, at);
		var text = Encoding.ASCII.GetString(bytes, at, end - at);
		at = end + 1;
		return text;
	}
}
