using System.Runtime.InteropServices;

using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The one filter every mip level is made by, whether a texture is created whole or updated in place. Flat images are
/// covered through <see cref="TextureDataTests"/>; this is what else it does: a volume's depth, half floats, and going down
/// a chain in one buffer.
/// </summary>
public class MipFilterTests
{
	[Test]
	public void A_volume_averages_eight_texels_two_of_them_deep()
	{
		// 2×2×2, a different amount in each texel, in one channel
		var source = new byte[8 * 4];
		byte[] red = [10, 20, 30, 40, 50, 60, 70, 83];
		for (var i = 0; i < red.Length; i++)
			source[i * 4] = red[i];
		var halved = new byte[4];

		MipFilter.Halve(TextureFormat.Rgba8Unorm, (2, 2, 2), source, halved).ShouldBe(4);

		halved.ShouldBe([(byte)((red.Sum(r => r) + 4) / 8), 0, 0, 0]);
	}

	[Test]
	public void A_volume_s_odd_last_slice_is_left_out_as_an_odd_last_row_is()
	{
		// 1×1×5: slices 0 and 1 make the first of two, 2 and 3 the second, and 4 has no partner
		byte[] slices = [0, 0, 0, 0, 100, 0, 0, 0, 40, 0, 0, 0, 60, 0, 0, 0, 255, 0, 0, 0];
		var halved = new byte[8];

		MipFilter.Halve(TextureFormat.Rgba8Unorm, (1, 1, 5), slices, halved).ShouldBe(8);

		(halved[0], halved[4]).ShouldBe(((byte)50, (byte)50));
	}

	[Test]
	public void Srgb_slices_average_in_linear_light()
	{
		// Black over white is half the light, which sRGB stores as 188 and not 128. Alpha is not light, and is.
		byte[] slices = [0, 0, 0, 0, 255, 255, 255, 255];
		var halved = new byte[4];

		MipFilter.Halve(TextureFormat.Rgba8Srgb, (1, 1, 2), slices, halved);

		halved.ShouldBe([188, 188, 188, 128]);
	}

	[Test]
	public void Half_floats_average_past_one()
	{
		Half[] texels = [(Half)8f, (Half)0f, (Half)(-2f), (Half)1f, (Half)0f, (Half)4f, (Half)2f, (Half)1f];
		var halved = new Half[4];

		MipFilter.Halve(TextureFormat.Rgba16F, (2, 1, 1), MemoryMarshal.AsBytes<Half>(texels), MemoryMarshal.AsBytes<Half>(halved)).ShouldBe(8);
		halved.ShouldBe([(Half)4f, (Half)2f, (Half)0f, (Half)1f]);

		MipFilter.Halve(TextureFormat.Rgba16F, (1, 1, 2), MemoryMarshal.AsBytes<Half>(texels), MemoryMarshal.AsBytes<Half>(halved)).ShouldBe(8);
		halved.ShouldBe([(Half)4f, (Half)2f, (Half)0f, (Half)1f]);
	}

	[Test]
	[Arguments(TextureFormat.Rgba8Srgb, 13, 6, 1)]
	[Arguments(TextureFormat.Rgba8Unorm, 1, 9, 1)]
	[Arguments(TextureFormat.Rgba8Srgb, 7, 5, 11)]
	[Arguments(TextureFormat.Rgba16F, 6, 13, 5)]
	public void A_chain_made_in_one_buffer_is_the_chain_made_level_by_level(TextureFormat format, int width, int height, int depth)
	{
		var texels = new byte[width * height * depth * format.BytesPerTexel];
		var random = new Random(3);
		if (format == TextureFormat.Rgba16F)
			foreach (ref var half in MemoryMarshal.Cast<byte, Half>(texels.AsSpan()))
				half = (Half)(random.NextSingle() * 20 - 5);
		else
			random.NextBytes(texels);

		var size = (Width: width, Height: height, Depth: depth);
		var inPlace = texels.ToArray();
		var above = texels;
		while (size != (1, 1, 1))
		{
			var next = (Width: Math.Max(1, size.Width / 2), Height: Math.Max(1, size.Height / 2), Depth: Math.Max(1, size.Depth / 2));
			var apart = new byte[next.Width * next.Height * next.Depth * format.BytesPerTexel];
			MipFilter.Halve(format, size, above, apart).ShouldBe(apart.Length);
			MipFilter.Halve(format, size, inPlace.AsSpan(0, above.Length), inPlace);
			inPlace.AsSpan(0, apart.Length).SequenceEqual(apart).ShouldBeTrue($"{next} of {format}");
			(size, above) = (next, apart);
		}
	}
}
