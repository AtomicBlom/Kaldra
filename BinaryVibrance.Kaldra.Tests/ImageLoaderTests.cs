using BinaryVibrance.Kaldra.Assets;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>Files of one size loaded as the layers of an array: in the order given, and refused by name when one doesn't fit.</summary>
public class ImageLoaderTests
{
	[Test]
	public void Files_become_layers_in_the_order_they_are_given()
	{
		using var folder = new Pictures();
		// Neither the order of the names nor of the files' making
		string[] paths = [folder.Make("tile2.png", 4, 2, red: 20), folder.Make("tile10.png", 4, 2, red: 100), folder.Make("tile1.png", 4, 2, red: 10)];

		var tiles = ImageLoader.LoadLayers(paths, TextureFormat.Rgba8Srgb);

		tiles.Descriptor.ShouldBe(TextureDescriptor.Array(4, 2, 3, TextureFormat.Rgba8Srgb, mips: true));
		Enumerable.Range(0, 3).Select(layer => tiles.Levels[layer * tiles.Descriptor.MipLevels].Pixels[0]).ShouldBe(new byte[] { 20, 100, 10 });
		ImageLoader.LoadLayers(paths, TextureFormat.Rgba8Unorm, generateMips: false).Descriptor.ShouldBe(TextureDescriptor.Array(4, 2, 3, TextureFormat.Rgba8Unorm));
	}

	[Test]
	public void A_file_of_another_size_is_named_with_both_sizes()
	{
		using var folder = new Pictures();
		string[] paths = [folder.Make("grass.png", 4, 4, red: 1), folder.Make("sand.png", 4, 4, red: 2), folder.Make("tree.png", 4, 8, red: 3)];

		var refused = Should.Throw<InvalidDataException>(() => ImageLoader.LoadLayers(paths, TextureFormat.Rgba8Srgb)).Message;

		refused.ShouldContain("tree.png");
		refused.ShouldContain("4×8");
		refused.ShouldContain("grass.png");
		refused.ShouldContain("4×4");
	}

	[Test]
	public void No_files_and_a_missing_file_are_refused()
	{
		using var folder = new Pictures();

		Should.Throw<ArgumentException>(() => ImageLoader.LoadLayers([], TextureFormat.Rgba8Srgb));
		Should.Throw<FileNotFoundException>(() => ImageLoader.LoadLayers([folder.Make("grass.png", 4, 4, red: 1), "nowhere.png"], TextureFormat.Rgba8Srgb)).Message.ShouldContain("nowhere.png");
	}

	// A folder of PNGs, each of one colour, deleted afterwards
	private sealed class Pictures : IDisposable
	{
		private readonly string _folder = Directory.CreateTempSubdirectory("kaldra-pictures-").FullName;

		public string Make(string name, int width, int height, byte red)
		{
			var texels = new byte[width * height * 4];
			for (var i = 0; i < texels.Length; i += 4)
				(texels[i], texels[i + 3]) = (red, 255);
			var path = Path.Combine(_folder, name);
			PngWriter.WriteRgba(path, width, height, texels);
			return path;
		}

		public void Dispose() => Directory.Delete(_folder, recursive: true);
	}
}
