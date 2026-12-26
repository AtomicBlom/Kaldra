using BinaryVibrance.Kaldra.Core.Hosting;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Where the next presented frame is to be captured to: a file, or the app that asked for its pixels. A backend copies its
/// present target out the same way for either and hands the copy to <see cref="EngineBase"/>.
/// </summary>
public sealed class CaptureRequest
{
	/// <summary>The file to write, or null when the pixels go to <see cref="Taken"/>.</summary>
	public string? Path { get; }

	/// <summary>What the app wants called with the pixels, or null when they go to <see cref="Path"/>.</summary>
	public Action<CapturedFrame>? Taken { get; }

	/// <summary>A capture to the file at <paramref name="path"/>, whose extension picks its format.</summary>
	public CaptureRequest(string path)
	{
		ArgumentNullException.ThrowIfNull(path);
		Path = path;
	}

	/// <summary>A capture whose pixels go to <paramref name="taken"/>.</summary>
	public CaptureRequest(Action<CapturedFrame> taken)
	{
		ArgumentNullException.ThrowIfNull(taken);
		Taken = taken;
	}

	/// <summary>Whether a frame laid out as <paramref name="layout"/> can be given to what asked for it.</summary>
	public bool Accepts(CaptureLayout layout) => Path is null || CaptureWriter.CanWrite(layout, Path);
}
