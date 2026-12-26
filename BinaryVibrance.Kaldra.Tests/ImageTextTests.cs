using System.Runtime.InteropServices;
using System.Text;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The text kept in a picture's file (<see cref="ImageText"/>), in a PNG and in an OpenEXR file: any language comes back as
/// it was written, the picture is the same with it or without, and a keyword the format has no room for is refused rather
/// than written wrong.
/// </summary>
public class ImageTextTests
{
	private static readonly byte[] TwoPixels = [1, 2, 3, 4, 5, 6, 7, 8];

	[Test]
	public void Text_comes_back_in_the_order_it_was_written()
	{
		ImageText[] texts =
		[
			new("Comment", "There's a floating puddle here\nand another above it"),
			new("Comment", "Déjà vu"),
			new("Marks", "水たまり 🕯"),
			new("Title", ""),
		];

		var read = PngReader.Texts(Write(texts));

		read.Select(t => t.Text).ShouldBe(texts);
		read.Select(t => t.Chunk).ShouldBe(["tEXt", "tEXt", "iTXt", "tEXt"]);
	}

	[Test]
	[Arguments("\u007F")]
	[Arguments("\u0085")]
	[Arguments("\r")]
	[Arguments("\t")]
	public void A_control_character_takes_the_chunk_that_defines_it(string control)
	{
		var text = new ImageText("Comment", $"one{control}two");

		var read = PngReader.Texts(Write([text])).ShouldHaveSingleItem();

		read.Text.ShouldBe(text);
		read.Chunk.ShouldBe("iTXt");
	}

	[Test]
	public void Text_leaves_the_picture_as_it_was()
	{
		var path = Path.Combine(Path.GetTempPath(), $"kaldra-text-{Guid.NewGuid():N}.png");
		try
		{
			PngWriter.WriteRgba(path, 2, 1, TwoPixels, new ImageText("Comment", "漢字"));
			var (w, h, rgba) = PngReader.Read(path);
			(w, h).ShouldBe((2, 1));
			rgba.ShouldBe(TwoPixels);
		}
		finally
		{
			File.Delete(path);
		}
	}

	[Test]
	[Arguments("")]
	[Arguments(" Comment")]
	[Arguments("Comment ")]
	[Arguments("Two  spaces")]
	[Arguments("Two\nlines")]
	[Arguments("注釈")]
	[Arguments("A keyword of eighty characters, which is one more than the PNG format has room for")]
	public void A_keyword_a_png_cannot_hold_is_refused(string keyword)
	{
		Should.Throw<ArgumentException>(() => Write([new ImageText(keyword, "text")]));
	}

	[Test]
	public void A_text_with_a_null_in_it_is_refused_before_anything_is_written()
	{
		using var file = new MemoryStream();
		Should.Throw<ArgumentException>(() => PngWriter.WriteRgba(file, 2, 1, TwoPixels, new ImageText("Comment", "cut\0short")));
		file.Length.ShouldBe(0);
	}

	[Test]
	public void A_keyword_refused_leaves_the_file_there_was()
	{
		var path = Path.Combine(Path.GetTempPath(), $"kaldra-text-{Guid.NewGuid():N}");
		try
		{
			File.WriteAllText(path, "an earlier picture");
			Should.Throw<ArgumentException>(() => PngWriter.WriteRgba(path, 2, 1, TwoPixels, new ImageText("", "text")));
			Should.Throw<ArgumentException>(() => ExrWriter.WriteRgba(path, 1, 1, new Half[4], 80f, new ImageText("", "text")));
			File.ReadAllText(path).ShouldBe("an earlier picture");
		}
		finally
		{
			File.Delete(path);
		}
	}

	[Test]
	public void A_frame_of_another_format_is_refused_rather_than_misread()
	{
		using var file = new MemoryStream();
		var frame = new CapturedFrame(1, 1, Format.Rgba32F, new byte[16]);
		Should.Throw<ArgumentException>(() => CaptureWriter.Write(file, exr: false, frame));
		Should.Throw<ArgumentException>(() => CaptureWriter.Write(file, exr: true, frame));
		file.Length.ShouldBe(0);
	}

	[Test]
	public void An_exr_keeps_its_text_as_attributes_and_its_highlights()
	{
		var pixels = MemoryMarshal.AsBytes<Half>([(Half)4f, (Half)0.5f, (Half)0f, (Half)1f]).ToArray();
		var frame = new CapturedFrame(1, 1, Format.Rgba16F, pixels);

		using var file = new MemoryStream();
		CaptureWriter.Write(file, exr: true, frame, new ImageText("comments", "The sky's too bright"), new ImageText("märke", "水たまり\nhere"));
		var image = ExrReader.Read(file.ToArray());

		Encoding.UTF8.GetString(image.Attributes["comments"]).ShouldBe("The sky's too bright");
		Encoding.UTF8.GetString(image.Attributes["märke"]).ShouldBe("水たまり\nhere");
		image.At(0, 0, 0).ShouldBe(4f);
	}

	[Test]
	public void One_frame_goes_to_either_format_with_its_text()
	{
		var frame = new CapturedFrame(2, 1, Format.Rgba8Srgb, TwoPixels);

		using var png = new MemoryStream();
		CaptureWriter.Write(png, exr: false, frame, new ImageText("Comment", "a png"));
		using var exr = new MemoryStream();
		CaptureWriter.Write(exr, exr: true, frame, new ImageText("comments", "an exr"));

		PngReader.Texts(png.ToArray()).ShouldHaveSingleItem().Text.ShouldBe(new ImageText("Comment", "a png"));
		Encoding.UTF8.GetString(ExrReader.Read(exr.ToArray()).Attributes["comments"]).ShouldBe("an exr");
	}

	[Test]
	[Arguments("")]
	[Arguments("whiteLuminance")]
	[Arguments("type")]
	[Arguments("version")]
	[Arguments("tiles")]
	[Arguments("chunkCount")]
	[Arguments("a name of more than 31 characters")]
	public void A_keyword_an_exr_cannot_hold_is_refused_before_anything_is_written(string keyword)
	{
		using var file = new MemoryStream();
		Should.Throw<ArgumentException>(() => ExrWriter.WriteRgba(file, 1, 1, new Half[4], 80f, new ImageText(keyword, "text")));
		file.Length.ShouldBe(0);
	}

	[Test]
	public void An_exr_has_one_text_of_a_keyword()
	{
		using var file = new MemoryStream();
		Should.Throw<ArgumentException>(() => ExrWriter.WriteRgba(file, 1, 1, new Half[4], 80f, new ImageText("comments", "one"), new ImageText("comments", "two")));
	}

	private static byte[] Write(ImageText[] texts)
	{
		using var file = new MemoryStream();
		PngWriter.WriteRgba(file, 2, 1, TwoPixels, texts);
		return file.ToArray();
	}
}
