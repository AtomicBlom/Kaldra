using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>Short forms of the commonest texture calls on an <see cref="IEngine"/>.</summary>
public static class EngineTextures
{
	extension(IEngine engine)
	{
		/// <summary>
		/// Make a flat texture of one mip level with nothing in it: <see cref="IEngine.CreateTexture(in TextureDescriptor)"/>
		/// of <see cref="TextureDescriptor.Flat"/>.
		/// </summary>
		/// <param name="width">Width in texels.</param>
		/// <param name="height">Height in texels.</param>
		/// <param name="format">The pixel encoding.</param>
		public Texture CreateTexture(int width, int height, TextureFormat format) =>
			engine.CreateTexture(TextureDescriptor.Flat(width, height, format));

		/// <summary>
		/// Write one whole layer of an array, face of a cube or slice of a volume, and with it that layer's mips:
		/// <see cref="IEngine.UpdateTexture(Texture, TextureRegion, ReadOnlySpan{byte})"/> of
		/// <see cref="TextureRegion.Layer"/>. The other layers stay as they are.
		/// </summary>
		/// <param name="texture">The texture.</param>
		/// <param name="layer">Which layer, from 0.</param>
		/// <param name="texels">The layer's texels, rows tightly packed.</param>
		public void UpdateTexture(Texture texture, int layer, ReadOnlySpan<byte> texels) =>
			engine.UpdateTexture(texture, TextureRegion.Layer(texture, layer), texels);
	}
}
