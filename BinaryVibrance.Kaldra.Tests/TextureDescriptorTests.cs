using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// What a texture is, apart from its texels (<see cref="TextureDescriptor"/>), and the rules it is held to before any
/// backend sees it: the device's limits (<see cref="TextureLimits"/>) and what an update may write
/// (<see cref="TextureUpdates"/>). Needs no device.
/// </summary>
public class TextureDescriptorTests
{
	private const TextureFormat Rgba = TextureFormat.Rgba8Unorm;

	[Test]
	public void Each_shape_says_how_many_images_it_has_and_how_deep_they_are()
	{
		Of(TextureDescriptor.Flat(8, 4, Rgba)).ShouldBe((TextureShape.Flat, 8, 4, 1, 1));
		Of(TextureDescriptor.Array(8, 4, 6, Rgba)).ShouldBe((TextureShape.Array, 8, 4, 6, 1));
		Of(TextureDescriptor.Cube(8, Rgba)).ShouldBe((TextureShape.Cube, 8, 8, 6, 1));
		Of(TextureDescriptor.Volume(8, 4, 6, Rgba)).ShouldBe((TextureShape.Volume, 8, 4, 1, 6));

		static (TextureShape, int, int, int, int) Of(TextureDescriptor d) => (d.Shape, d.Width, d.Height, d.Layers, d.Depth);
	}

	[Test]
	public void An_array_of_six_squares_is_not_a_cube()
	{
		var array = TextureDescriptor.Array(8, 8, 6, Rgba);

		array.ShouldNotBe(TextureDescriptor.Cube(8, Rgba));
		new Texture(1, array).Shape.ShouldBe(TextureShape.Array);
	}

	[Test]
	public void Mips_go_down_to_one_texel_of_the_longest_side_and_only_a_volume_s_depth_is_one()
	{
		TextureDescriptor.Flat(8, 4, Rgba).MipLevels.ShouldBe(1);
		TextureDescriptor.Flat(8, 4, Rgba, mips: true).MipLevels.ShouldBe(4);
		// 64 layers of 8×8 are 8×8 images still, however many there are
		TextureDescriptor.Array(8, 8, 64, Rgba, mips: true).MipLevels.ShouldBe(4);
		TextureDescriptor.Volume(8, 8, 64, Rgba, mips: true).MipLevels.ShouldBe(7);
	}

	[Test]
	public void A_level_halves_each_side_and_never_goes_below_one_texel()
	{
		var volume = TextureDescriptor.Volume(12, 3, 5, Rgba, mips: true);

		Enumerable.Range(0, volume.MipLevels).Select(volume.SizeAt).ShouldBe([(12, 3, 5), (6, 1, 2), (3, 1, 1), (1, 1, 1)]);
		TextureDescriptor.Array(4, 4, 5, Rgba, mips: true).SizeAt(2).ShouldBe((1, 1, 1));
	}

	[Test]
	public void A_side_or_a_count_below_one_is_refused()
	{
		Should.Throw<ArgumentOutOfRangeException>(() => TextureDescriptor.Flat(0, 4, Rgba)).ParamName.ShouldBe("width");
		Should.Throw<ArgumentOutOfRangeException>(() => TextureDescriptor.Flat(4, -1, Rgba)).ParamName.ShouldBe("height");
		Should.Throw<ArgumentOutOfRangeException>(() => TextureDescriptor.Array(4, 4, 0, Rgba)).ParamName.ShouldBe("layers");
		Should.Throw<ArgumentOutOfRangeException>(() => TextureDescriptor.Volume(4, 4, 0, Rgba)).ParamName.ShouldBe("depth");
	}

	[Test]
	public void A_texture_past_a_limit_is_refused_by_the_name_of_that_limit()
	{
		// The least any device has: 8192 across, 256 layers, 2048 to a volume's side
		var device = TestCapabilities.Minimal;

		foreach (var fits in (ReadOnlySpan<TextureDescriptor>)
			[
				TextureDescriptor.Flat(8192, 8192, Rgba), TextureDescriptor.Array(8192, 1, 256, Rgba),
				TextureDescriptor.Cube(8192, Rgba), TextureDescriptor.Volume(2048, 2048, 2048, Rgba),
			])
		{
			TextureLimits.Check(fits, device);
		}

		Refused(TextureDescriptor.Flat(8193, 1, Rgba)).ShouldContain(nameof(EngineCapabilities.MaxTextureSize));
		Refused(TextureDescriptor.Array(1, 8193, 2, Rgba)).ShouldContain(nameof(EngineCapabilities.MaxTextureSize));
		Refused(TextureDescriptor.Cube(8193, Rgba)).ShouldContain(nameof(EngineCapabilities.MaxTextureSize));
		Refused(TextureDescriptor.Array(1, 1, 257, Rgba)).ShouldSatisfyAllConditions(
			message => message.ShouldContain(nameof(EngineCapabilities.MaxTextureLayers)), message => message.ShouldContain("257"), message => message.ShouldContain("256"));
		Refused(TextureDescriptor.Volume(1, 1, 2049, Rgba)).ShouldContain(nameof(EngineCapabilities.MaxVolumeSize));
		Refused(TextureDescriptor.Volume(2049, 1, 1, Rgba)).ShouldContain(nameof(EngineCapabilities.MaxVolumeSize));

		string Refused(TextureDescriptor texture) => Should.Throw<NotSupportedException>(() => TextureLimits.Check(texture, device), $"{texture}").Message;
	}

	[Test]
	public void The_empty_descriptor_is_refused_with_the_way_to_make_one() =>
		Should.Throw<ArgumentException>(() => TextureLimits.Check(default, TestCapabilities.Permissive)).Message.ShouldContain("TextureDescriptor.Flat");

	[Test]
	public void An_update_lies_inside_the_images_there_are()
	{
		var array = TextureDescriptor.Array(4, 4, 3, Rgba);
		var volume = TextureDescriptor.Volume(4, 4, 3, Rgba);
		foreach (var texture in (ReadOnlySpan<TextureDescriptor>)[array, volume])
		{
			TextureUpdates.Check(7, texture, new TextureRegion(1, 2, 3, 2, Z: 1, Depth: 2), 3 * 2 * 2 * 4);
			foreach (var outside in (ReadOnlySpan<TextureRegion>)
				[
					new(0, 0, 4, 4, Z: 3), new(0, 0, 4, 4, Z: -1), new(0, 0, 4, 4, Z: 2, Depth: 2), new(0, 0, 4, 4, Depth: 0),
					new(0, 0, 4, 4, Z: int.MaxValue, Depth: int.MaxValue), new(1, 0, 4, 4),
				])
			{
				Should.Throw<ArgumentOutOfRangeException>(() => TextureUpdates.Check(7, texture, outside, 64), $"{outside} of {texture}").Message.ShouldContain("Z counts from 0 to 2");
			}
		}

		// A flat texture has the one image, and a cube six
		Should.Throw<ArgumentOutOfRangeException>(() => TextureUpdates.Check(7, TextureDescriptor.Flat(4, 4, Rgba), new TextureRegion(0, 0, 4, 4, Z: 1), 64));
		TextureUpdates.Check(7, TextureDescriptor.Cube(4, Rgba), new TextureRegion(0, 0, 4, 4, Z: 5), 64);
		Should.Throw<ArgumentOutOfRangeException>(() => TextureUpdates.Check(7, TextureDescriptor.Cube(4, Rgba), new TextureRegion(0, 0, 4, 4, Z: 6), 64));
	}

	[Test]
	public void An_update_carries_exactly_its_region()
	{
		var array = TextureDescriptor.Array(4, 4, 3, TextureFormat.Rgba16F);
		var region = new TextureRegion(0, 0, 4, 2, Z: 1, Depth: 2);

		TextureUpdates.Check(7, array, region, 4 * 2 * 2 * 8);
		foreach (var length in (ReadOnlySpan<int>)[0, 64, 127, 129])
			Should.Throw<ArgumentException>(() => TextureUpdates.Check(7, array, region, length)).Message.ShouldContain("128 bytes");
	}

	[Test]
	public void A_texture_with_mips_is_updated_a_whole_image_at_a_time()
	{
		TextureUpdates.Check(7, TextureDescriptor.Flat(4, 2, Rgba, mips: true), new TextureRegion(0, 0, 4, 2), 32);
		TextureUpdates.Check(7, TextureDescriptor.Array(4, 2, 5, Rgba, mips: true), new TextureRegion(0, 0, 4, 2, Z: 3, Depth: 2), 64);
		TextureUpdates.Check(7, TextureDescriptor.Volume(4, 2, 5, Rgba, mips: true), new TextureRegion(0, 0, 4, 2, Depth: 5), 160);

		Refused(TextureDescriptor.Flat(4, 2, Rgba, mips: true), new TextureRegion(0, 0, 3, 2)).ShouldContain("all of it");
		Refused(TextureDescriptor.Array(4, 2, 5, Rgba, mips: true), new TextureRegion(0, 0, 4, 1, Z: 3)).ShouldContain("whole layers");
		Refused(TextureDescriptor.Cube(4, Rgba, mips: true), new TextureRegion(1, 0, 3, 4, Z: 3)).ShouldContain("whole faces");
		// A slice of a volume is not an image of its own: the slices beside it are in its smaller levels
		Refused(TextureDescriptor.Volume(4, 2, 5, Rgba, mips: true), new TextureRegion(0, 0, 4, 2, Z: 1)).ShouldContain("all of it");

		static string Refused(TextureDescriptor texture, TextureRegion region) =>
			Should.Throw<InvalidOperationException>(() => TextureUpdates.Check(7, texture, region, region.Width * region.Height * 4), $"{region} of {texture}").Message;
	}

	[Test]
	public void The_regions_of_a_texture_s_own_layers_come_from_its_handle()
	{
		var array = new Texture(3, TextureDescriptor.Array(8, 4, 6, Rgba));
		var volume = new Texture(4, TextureDescriptor.Volume(8, 4, 6, Rgba));

		TextureRegion.Layer(array, 2).ShouldBe(new TextureRegion(0, 0, 8, 4, Z: 2, Depth: 1));
		TextureRegion.All(array).ShouldBe(new TextureRegion(0, 0, 8, 4, Z: 0, Depth: 6));
		TextureRegion.All(volume).ShouldBe(new TextureRegion(0, 0, 8, 4, Z: 0, Depth: 6));
		TextureRegion.All(new Texture(5, 8, 4)).ShouldBe(new TextureRegion(0, 0, 8, 4));
	}
}
