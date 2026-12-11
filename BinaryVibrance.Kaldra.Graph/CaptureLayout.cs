namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// How a present target's pixels lie in memory once a backend has copied them out for <see cref="CaptureWriter"/>: the
/// neutral name for the handful of swapchain formats a capture can read, so the file writing is shared by every backend
/// rather than repeated in each.
/// </summary>
public enum CaptureLayout
{
	/// <summary>Four bytes a pixel, red first, display-encoded (sRGB): an SDR present target.</summary>
	Rgba8,

	/// <summary>Four bytes a pixel, blue first, display-encoded (sRGB): an SDR present target.</summary>
	Bgra8,

	/// <summary>
	/// Four half floats a pixel, red first, linear scRGB (Rec. 709 primaries, 1.0 is 80 nits, values above 1 brighter
	/// still): an HDR present target. Only an OpenEXR capture can hold it.
	/// </summary>
	Rgba16Float,
}
