using BinaryVibrance.Kaldra.Backend.Metal.Interop;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The host's <c>CAMetalLayer</c>: each frame draws into the next of its drawables and presents it. The drawables are
/// only drawn into, which costs least, except while a capture waits for a frame it can copy out of.
/// </summary>
internal sealed class MetalLayerPresentTarget : IMetalPresentTarget
{
	private readonly MetalLayer _layer;
	private bool _framebufferOnly = true;

	public MetalLayerPresentTarget(MetalSurface surface, MtlDevice device, Mtl.PixelFormat format, int width, int height)
	{
		_layer = new MetalLayer(surface.Layer);
		_layer.SetDevice(device);
		_layer.SetPixelFormat(format);
		_layer.SetFramebufferOnly(true);
		_layer.SetDrawableSize(width, height);
	}

	public bool Acquire(int slot, bool readable, out MetalFrameImage image)
	{
		if (_framebufferOnly == readable)
		{
			_framebufferOnly = !readable;
			_layer.SetFramebufferOnly(_framebufferOnly);
		}
		var drawable = _layer.NextDrawable();
		if (drawable == 0)
		{
			image = default;
			return false;
		}
		// A drawable the layer made before it was told may still be framebuffer-only; the capture waits for one that isn't.
		var texture = MetalLayer.DrawableTexture(drawable);
		image = new MetalFrameImage(texture, drawable, readable && !new MtlTexture(texture).IsFramebufferOnly);
		return true;
	}

	public void Resize(int width, int height) => _layer.SetDrawableSize(width, height);

	// The layer is the host's, and the drawables are autoreleased.
	public void Dispose()
	{
	}
}
