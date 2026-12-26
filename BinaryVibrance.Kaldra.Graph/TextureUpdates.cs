using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// The rules <c>IEngine.UpdateTexture</c> holds a texture to, shared so that every backend
/// refuses the same updates with the same words. A backend reads the shape from its own store and asks here before it
/// copies anything.
/// </summary>
public static class TextureUpdates
{
	/// <summary>
	/// Refuse an update the texture cannot take in place: one with a mip chain (the new texels would leave its smaller
	/// levels showing the old image) or more than one layer (a cube's six faces), a region that isn't inside it, or texels
	/// that are not exactly the region's, rows tightly packed.
	/// </summary>
	/// <param name="textureId">The texture's id, for the message.</param>
	/// <param name="width">Its width in texels.</param>
	/// <param name="height">Its height in texels.</param>
	/// <param name="bytesPerTexel">The size of one texel of its format.</param>
	/// <param name="mipLevels">How many mip levels it was created with.</param>
	/// <param name="layers">How many layers it has: 6 for a cube, otherwise 1.</param>
	/// <param name="region">What the update writes.</param>
	/// <param name="length">How many bytes the update carries.</param>
	public static void Check(int textureId, int width, int height, int bytesPerTexel, int mipLevels, int layers, in TextureRegion region, int length)
	{
		if (mipLevels != 1 || layers != 1)
		{
			throw new InvalidOperationException(
				$"Texture {textureId} cannot be updated in place: it has {mipLevels} mip level(s) and {layers} layer(s), and " +
				"IEngine.UpdateTexture writes one level of one layer. Create a texture that changes with generateMips: false, " +
				"or create a new texture and release the old one.");
		}
		CheckInside(textureId, width, height, region);
		var expected = (long)region.Width * region.Height * bytesPerTexel;
		if (length != expected)
		{
			throw new ArgumentException(
				$"Texture {textureId} is {width}×{height} at {bytesPerTexel} bytes a texel, so an update of {region.Width}×{region.Height} " +
				$"of it is {expected} bytes, rows tightly packed; got {length}. A texture's size and format are fixed when it is created.",
				"texels");
		}
	}

	/// <summary>Refuse a region that reaches outside the texture, or holds nothing.</summary>
	/// <param name="textureId">The texture's id, for the message.</param>
	/// <param name="width">Its width in texels.</param>
	/// <param name="height">Its height in texels.</param>
	/// <param name="region">What the update would write.</param>
	private static void CheckInside(int textureId, int width, int height, in TextureRegion region)
	{
		// In 64 bits, so that a region too big to add up is refused like any other
		var isInside = region is { X: >= 0, Y: >= 0, Width: > 0, Height: > 0 }
			&& (long)region.X + region.Width <= width
			&& (long)region.Y + region.Height <= height;
		if (!isInside)
		{
			throw new ArgumentOutOfRangeException(nameof(region), region,
				$"Texture {textureId} is {width}×{height}, and an update has to be a rectangle of at least one texel inside it.");
		}
	}
}
