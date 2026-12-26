using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Refuses a texture the device can't hold, by the limits its <see cref="EngineCapabilities"/> report, so that every
/// backend says it the same way and before it has made anything.
/// </summary>
public static class TextureLimits
{
	/// <summary>Refuse a texture past one of the device's limits, naming the limit.</summary>
	/// <param name="texture">What is about to be created.</param>
	/// <param name="device">What the device can hold.</param>
	/// <exception cref="ArgumentException">The descriptor is <c>default</c>, which describes nothing.</exception>
	/// <exception cref="NotSupportedException">The texture is past a limit.</exception>
	public static void Check(in TextureDescriptor texture, EngineCapabilities device)
	{
		if (texture.Width == 0)
			throw new ArgumentException("An empty TextureDescriptor describes no texture. Make one with TextureDescriptor.Flat, Array, Cube or Volume.", nameof(texture));

		var (largest, name) = texture.Shape == TextureShape.Volume
			? (device.MaxVolumeSize, nameof(EngineCapabilities.MaxVolumeSize))
			: (device.MaxTextureSize, nameof(EngineCapabilities.MaxTextureSize));
		if (Math.Max(Math.Max(texture.Width, texture.Height), texture.Depth) > largest)
		{
			throw new NotSupportedException(
				$"This device can't hold {texture}: no side may be longer than {largest} texels (EngineCapabilities.{name}).");
		}

		if (texture.Shape == TextureShape.Array && texture.Layers > device.MaxTextureLayers)
		{
			throw new NotSupportedException(
				$"This device can't hold {texture}: an array has at most {device.MaxTextureLayers} layers " +
				$"(EngineCapabilities.{nameof(EngineCapabilities.MaxTextureLayers)}). Make several arrays, or put several pictures on each layer.");
		}
	}
}
