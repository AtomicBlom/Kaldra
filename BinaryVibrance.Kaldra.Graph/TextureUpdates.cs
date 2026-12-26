using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// The rules <c>IEngine.UpdateTexture</c> holds a texture to, in one place, so that every backend refuses the same updates
/// with the same words.
/// </summary>
public static class TextureUpdates
{
	/// <summary>
	/// Where one entry of a <see cref="TextureData"/>'s levels goes in the texture made from it: which mip level, and the
	/// region of that level, which is a whole layer, or the whole depth of a volume.
	/// </summary>
	/// <param name="texture">What the texture is.</param>
	/// <param name="index">The entry's index in <see cref="TextureData.Levels"/>.</param>
	public static (int Level, TextureRegion Region) PlaceOf(in TextureDescriptor texture, int index)
	{
		var (layer, level) = Math.DivRem(index, texture.MipLevels);
		var (width, height, depth) = texture.SizeAt(level);
		return (level, new TextureRegion(0, 0, width, height, layer, depth));
	}

	/// <summary>
	/// Refuse an update the texture cannot take in place: a region that isn't inside it, texels that are not exactly the
	/// region's, or part of an image whose smaller levels could not be made again from that part alone.
	/// </summary>
	/// <param name="textureId">The texture's id, for the message.</param>
	/// <param name="texture">What the texture is.</param>
	/// <param name="region">What the update writes.</param>
	/// <param name="length">How many bytes the update carries.</param>
	public static void Check(int textureId, in TextureDescriptor texture, in TextureRegion region, int length)
	{
		var isVolume = texture.Shape == TextureShape.Volume;
		var images = isVolume ? texture.Depth : texture.Layers;

		// In 64 bits, so that a region too big to add up is refused like any other
		var isInside = region is { X: >= 0, Y: >= 0, Z: >= 0, Width: > 0, Height: > 0, Depth: > 0 }
			&& (long)region.X + region.Width <= texture.Width
			&& (long)region.Y + region.Height <= texture.Height
			&& (long)region.Z + region.Depth <= images;
		if (!isInside)
		{
			throw new ArgumentOutOfRangeException(nameof(region), region,
				$"Texture {textureId} is {texture}, and an update has to be a region of at least one texel inside it." +
				(images > 1 ? $" Z counts from 0 to {images - 1}." : ""));
		}

		if (texture.MipLevels > 1)
		{
			var isWholeImages = region.Width == texture.Width && region.Height == texture.Height
				&& (!isVolume || region.Depth == texture.Depth);
			if (!isWholeImages)
			{
				var whole = texture.Shape switch
				{
					TextureShape.Array => "whole layers",
					TextureShape.Cube => "whole faces",
					_ => "all of it",
				};
				throw new InvalidOperationException(
					$"Texture {textureId} is {texture} with {texture.MipLevels} mip levels, so an update writes {whole}, not a region of " +
					$"{region.Width}×{region.Height}×{region.Depth}: its smaller levels are made again from the new texels, and those at the " +
					"region's edge need the texels around it, which the engine keeps no copy of. Update the whole image, or create the " +
					"texture without mips.");
			}
		}

		var texel = texture.Format.BytesPerTexel;
		var expected = (Int128)region.Width * region.Height * region.Depth * texel;
		if (length != expected)
		{
			throw new ArgumentException(
				$"Texture {textureId} is {texture} at {texel} bytes a texel, so an update of {region.Width}×{region.Height}×{region.Depth} " +
				$"of it is {expected} bytes, rows tightly packed; got {length}. A texture's size and format are fixed when it is created.",
				"texels");
		}
	}
}
