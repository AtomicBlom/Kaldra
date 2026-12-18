using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Diagnostics;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The host's <c>CAMetalLayer</c>: each frame draws into the next of its drawables and presents it. The drawables are
/// only drawn into, which costs least, except while a capture waits for a frame it can copy out of. They are sRGB bytes,
/// or for HDR output half floats in extended linear sRGB, Metal's counterpart of the scRGB the other backends present:
/// linear, with sRGB's primaries, values above 1 kept. Where scRGB fixes 1.0 at 80 nits, here 1.0 is the display's SDR
/// white, which follows its brightness setting, and values above it are shown as far as the display's headroom goes.
/// </summary>
internal sealed class MetalLayerPresentTarget : IMetalPresentTarget
{
	private readonly MetalLayer _layer;
	private bool _framebufferOnly = true;

	/// <summary>
	/// Set the layer up to present this engine's frames: on <paramref name="device"/>, at <paramref name="width"/> by
	/// <paramref name="height"/> pixels, and in HDR when <paramref name="hdr"/> asks and the layer can show extended range.
	/// A layer that can't (iOS before 16) is drawn in SDR, and a warning says why.
	/// </summary>
	public MetalLayerPresentTarget(MetalSurface surface, MtlDevice device, bool hdr, int width, int height)
	{
		_layer = new MetalLayer(surface.Layer);
		_layer.SetDevice(device);
		HdrActive = hdr && _layer.CanShowExtendedRange;
		if (HdrActive)
			_layer.ShowExtendedRange();
		else if (hdr)
			KaldraLog.Warning("[metal] HDR output was asked for, but the layer can't show extended dynamic range, which needs iOS 16; presenting SDR.");
		Format = MetalFormatMapping.Backbuffer(HdrActive);
		_layer.SetPixelFormat(Format);
		_layer.SetFramebufferOnly(true);
		_layer.SetDrawableSize(width, height);
	}

	public Mtl.PixelFormat Format { get; }

	public bool HdrActive { get; }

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
