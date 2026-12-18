using BinaryVibrance.Kaldra.Backend.Metal.Interop;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// Textures the engine draws into when it has no window: one per frame slot, so a frame never draws over one the GPU
/// may still be copying out of. Nothing is presented; a capture or a test reads them. The engine uses these for
/// <see cref="BinaryVibrance.Kaldra.Core.Hosting.Surface.Offscreen"/>, which is how the tests run on Metal.
/// </summary>
internal sealed class MetalOffscreenTarget : IMetalPresentTarget
{
	private readonly MtlDevice _device;
	private readonly MtlTexture[] _textures;

	public MetalOffscreenTarget(MtlDevice device, bool hdr, int slots, int width, int height)
	{
		_device = device;
		HdrActive = hdr;
		Format = MetalFormatMapping.Backbuffer(hdr);
		_textures = new MtlTexture[slots];
		Create(width, height);
	}

	public Mtl.PixelFormat Format { get; }

	/// <summary>True when HDR output was asked for: with no display to show it on, half floats are all it takes.</summary>
	public bool HdrActive { get; }

	public bool Acquire(int slot, bool readable, out MetalFrameImage image)
	{
		image = new MetalFrameImage(_textures[slot].Handle, 0, true);
		return true;
	}

	// The engine has waited for its frames before it resizes, so no frame still reads the old textures.
	public void Resize(int width, int height)
	{
		Release();
		Create(width, height);
	}

	public void Dispose() => Release();

	private void Create(int width, int height)
	{
		var descriptor = MtlTextureDescriptor.Create(Mtl.TextureType.Type2D, Format, width, height,
			Mtl.TextureUsage.RenderTarget | Mtl.TextureUsage.ShaderRead, Mtl.StorageMode.Private);
		for (var i = 0; i < _textures.Length; i++)
		{
			_textures[i] = _device.NewTexture(descriptor);
			ObjC.SetLabel(_textures[i].Handle, "offscreen backbuffer");
		}
		descriptor.Release();
	}

	private void Release()
	{
		foreach (var texture in _textures)
			if (texture.Handle != 0)
				texture.Release();
		Array.Clear(_textures);
	}
}
