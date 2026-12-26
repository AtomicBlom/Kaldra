namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// Neutral facts about a <see cref="TextureFormat"/>, answered once here rather than in each backend's own switch.
/// </summary>
public static class TextureFormatExtensions
{
	extension(TextureFormat format)
	{
		/// <summary>Bytes one texel takes, tightly packed: what an image's rows are sized by.</summary>
		/// <exception cref="NotSupportedException">A format with no entry, which can only be a newly added one.</exception>
		public int BytesPerTexel => format switch
		{
			TextureFormat.Rgba8Srgb or TextureFormat.Rgba8Unorm => 4,
			TextureFormat.Rgba16F => 8,
			_ => throw new NotSupportedException(
				$"Texture format {format} has no defined texel size. Add it to TextureFormatExtensions.BytesPerTexel rather than to a backend."),
		};
	}
}
