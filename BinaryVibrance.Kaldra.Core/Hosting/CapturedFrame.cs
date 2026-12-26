using BinaryVibrance.Kaldra.Core.Graph;

namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>
/// A presented frame copied out for the app, from <see cref="IEngine.RequestCapture(Action{CapturedFrame})"/>. The copy is
/// the app's own: no later frame changes it.
/// </summary>
/// <param name="width">The frame's width in pixels.</param>
/// <param name="height">The frame's height in pixels.</param>
/// <param name="format">How the pixels are encoded: see <see cref="Format"/>.</param>
/// <param name="pixels">The rows, top first, with nothing between them.</param>
public sealed class CapturedFrame(int width, int height, Format format, ReadOnlyMemory<byte> pixels)
{
	/// <summary>The frame's width in pixels.</summary>
	public int Width { get; } = width;

	/// <summary>The frame's height in pixels.</summary>
	public int Height { get; } = height;

	/// <summary>
	/// <see cref="Format.Rgba8Srgb"/> for an SDR frame, whichever order its backend keeps the channels in, and
	/// <see cref="Format.Rgba16F"/> for an HDR one: linear scRGB, where 1.0 is 80 nits.
	/// </summary>
	public Format Format { get; } = format;

	/// <summary>
	/// The rows, top first, with nothing between them. Alpha is whatever the graph left in the target; presenting ignores it.
	/// </summary>
	public ReadOnlyMemory<byte> Pixels { get; } = pixels;
}
