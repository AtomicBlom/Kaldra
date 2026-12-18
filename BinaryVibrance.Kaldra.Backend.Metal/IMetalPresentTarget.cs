namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// Where the frames go: the host's <c>CAMetalLayer</c> (<see cref="MetalLayerPresentTarget"/>), or textures the engine owns
/// when there is no window (<see cref="MetalOffscreenTarget"/>, for <see cref="BinaryVibrance.Kaldra.Core.Hosting.Surface.Offscreen"/>).
/// </summary>
internal interface IMetalPresentTarget : IDisposable
{
	/// <summary>
	/// The image frame slot <paramref name="slot"/> draws into, or false when none came free and the frame is skipped.
	/// Asked for a <paramref name="readable"/> one, the target makes it one a blit can copy out of where it can, and says
	/// in <see cref="MetalFrameImage.Readable"/> whether it managed.
	/// </summary>
	bool Acquire(int slot, bool readable, out MetalFrameImage image);

	/// <summary>Size the images to come, in pixels.</summary>
	void Resize(int width, int height);
}
