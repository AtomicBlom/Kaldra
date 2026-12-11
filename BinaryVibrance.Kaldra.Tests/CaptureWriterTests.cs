using System.Buffers.Binary;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// <see cref="CaptureWriter"/> and <see cref="ExrWriter"/>: a copied-out frame becomes the file its path asks for, an HDR
/// frame keeps its values above 1 in an EXR and is refused a PNG, and an SDR frame reads the same in either. The EXRs are
/// read back with <see cref="ExrReader"/>, a decoder written apart from the writer.
/// </summary>
public class CaptureWriterTests
{
	[Test]
	public void An_exr_round_trips_half_floats_above_one_across_several_blocks()
	{
		// 37 lines: two full ZIP blocks of 16 and a short one, so block boundaries and the last block are both read.
		const int width = 23, height = 37;
		var rgba = new Half[width * height * 4];
		for (var y = 0; y < height; y++)
		{
			for (var x = 0; x < width; x++)
			{
				var i = (y * width + x) * 4;
				rgba[i] = (Half)(x * 0.5f);       // 0 to 11
				rgba[i + 1] = (Half)(y / 8f);     // 0 to 4.5
				rgba[i + 2] = (Half)(-0.25f + x * y * 0.001f);
				rgba[i + 3] = (Half)(x % 2);
			}
		}

		using var file = new MemoryStream();
		ExrWriter.WriteRgba(file, width, height, rgba, whiteLuminance: 80f);
		var image = ExrReader.Read(file.ToArray());

		image.Width.ShouldBe(width);
		image.Height.ShouldBe(height);
		for (var i = 0; i < rgba.Length; i++)
			image.Rgba[i].ShouldBe((float)rgba[i], $"value {i} (pixel {i / 4}, channel {i % 4})");
		BinaryPrimitives.ReadSingleLittleEndian(image.Attributes["whiteLuminance"]).ShouldBe(80f);
		image.Attributes["chromaticities"].Length.ShouldBe(32);
	}

	[Test]
	public void An_hdr_frame_is_written_to_an_exr_as_it_is()
	{
		// Two pixels of half-float scRGB, with a padded row pitch as a backend's copy can have.
		const int rowPitch = 32;
		var pixels = new byte[rowPitch];
		Span<Half> values = [(Half)4f, (Half)0.5f, (Half)0f, (Half)1f, (Half)0.25f, (Half)12f, (Half)1f, (Half)1f];
		for (var i = 0; i < values.Length; i++)
			BinaryPrimitives.WriteHalfLittleEndian(pixels.AsSpan(i * 2), values[i]);

		using var file = new MemoryStream();
		CaptureWriter.Write(file, exr: true, CaptureLayout.Rgba16Float, 2, 1, pixels, rowPitch);
		var image = ExrReader.Read(file.ToArray());

		image.At(0, 0, 0).ShouldBe(4f);
		image.At(0, 0, 1).ShouldBe(0.5f);
		image.At(1, 0, 1).ShouldBe(12f);
		image.At(1, 0, 3).ShouldBe(1f);
	}

	[Test]
	public void An_sdr_frame_is_decoded_from_srgb_into_an_exr()
	{
		// One BGRA pixel: blue 255, green 188 (about half in linear light), red 0.
		byte[] pixels = [255, 188, 0, 255];

		using var file = new MemoryStream();
		CaptureWriter.Write(file, exr: true, CaptureLayout.Bgra8, 1, 1, pixels, 4);
		var image = ExrReader.Read(file.ToArray());

		image.At(0, 0, 0).ShouldBe(0f);
		image.At(0, 0, 1).ShouldBe(0.5f, 0.01f);
		image.At(0, 0, 2).ShouldBe(1f, 0.001f);
		image.At(0, 0, 3).ShouldBe(1f, 0.001f);
	}

	[Test]
	public void An_hdr_frame_is_refused_a_png()
	{
		var pixels = new byte[8];
		using var file = new MemoryStream();
		Should.Throw<InvalidOperationException>(() => CaptureWriter.Write(file, exr: false, CaptureLayout.Rgba16Float, 1, 1, pixels, 8));
		CaptureWriter.CanWrite(CaptureLayout.Rgba16Float, "frame.png").ShouldBeFalse();
		CaptureWriter.CanWrite(CaptureLayout.Rgba16Float, "frame.EXR").ShouldBeTrue();
		CaptureWriter.CanWrite(CaptureLayout.Rgba8, "frame.exr").ShouldBeTrue();
	}

	[Test]
	public void An_sdr_frame_still_writes_the_same_png()
	{
		// BGRA with a row pitch wider than the row: the PNG is RGBA, the padding dropped.
		byte[] pixels = [10, 20, 30, 40, 50, 60, 70, 80, 0, 0, 0, 0];
		var path = Path.Combine(Path.GetTempPath(), $"kaldra-capture-{Guid.NewGuid():N}.png");
		try
		{
			CaptureWriter.Write(path, CaptureLayout.Bgra8, 2, 1, pixels, 12);
			var (w, h, rgba) = PngReader.Read(path);
			(w, h).ShouldBe((2, 1));
			rgba.ShouldBe([30, 20, 10, 40, 70, 60, 50, 80]);
		}
		finally
		{
			File.Delete(path);
		}
	}
}
