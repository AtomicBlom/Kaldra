using BinaryVibrance.Kaldra.Backend.Metal.Interop;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The offscreen targets a draw list's group-opacity layers draw into, one per nesting depth, each the size and format
/// of the pass being drawn in. A layer's subtree draws into its target at full alpha, then the target is composited back
/// once, faded. Made on first use and kept, so a steady frame makes none; a pass of another size or format makes them
/// again (Metal keeps the old ones alive for the frames still using them).
/// </summary>
internal sealed class MetalLayerTargets(MtlDevice device) : IDisposable
{
	private readonly List<MtlTexture> _targets = [];
	private int _width;
	private int _height;
	private Mtl.PixelFormat _format;

	/// <summary>Size the targets for the pass a draw list is drawing in.</summary>
	public void Configure(int width, int height, Mtl.PixelFormat format)
	{
		if (width == _width && height == _height && format == _format)
			return;
		Release();
		(_width, _height, _format) = (width, height, format);
	}

	/// <summary>The target for nesting depth <paramref name="depth"/>, from 0.</summary>
	public nint Acquire(int depth)
	{
		while (_targets.Count <= depth)
		{
			var descriptor = MtlTextureDescriptor.Create(Mtl.TextureType.Type2D, _format, _width, _height,
				Mtl.TextureUsage.RenderTarget | Mtl.TextureUsage.ShaderRead, Mtl.StorageMode.Private);
			var texture = device.NewTexture(descriptor);
			descriptor.Release();
			ObjC.SetLabel(texture.Handle, "draw-list layer");
			_targets.Add(texture);
		}
		return _targets[depth].Handle;
	}

	private void Release()
	{
		foreach (var target in _targets)
			target.Release();
		_targets.Clear();
	}

	public void Dispose() => Release();
}
