using BinaryVibrance.Kaldra.Backend.Metal.Interop;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The offscreen targets a draw list's group-opacity layers draw into. A layer's subtree draws into its target at full
/// alpha, then the target is composited back once, faded. A target matches the pass its list draws in, so targets are
/// pooled per (size, format), since one frame can layer UI on targets of several sizes (a HUD on the canvas and a panel on
/// its own texture), and within a size per nesting depth: nested layers need distinct targets at once, while siblings at
/// the same depth reuse one, Metal ordering the earlier composite's read before the next clear.
/// <para>
/// Made on first use and kept, so a steady frame makes none. A size no list has layered at for
/// <see cref="RetireAfterIdleFrames"/> frames (one a resize left behind) is released in <see cref="BeginFrame"/>; a command
/// buffer still in flight that names one of its targets holds its own reference, so Metal frees it once that work is done.
/// </para>
/// </summary>
internal sealed class MetalLayerTargets(MtlDevice device) : IDisposable
{
	/// <summary>
	/// How many frames a size's targets are kept without layering at it: long enough that a UI layering on and off (a fade
	/// now and then) keeps them, short enough that sizes a resize leaves behind go within a second.
	/// </summary>
	internal const int RetireAfterIdleFrames = 60;

	// One size and format's targets, indexed by nesting depth.
	private sealed class SizeClass(int width, int height, Mtl.PixelFormat format)
	{
		public readonly int Width = width, Height = height;
		public readonly Mtl.PixelFormat Format = format;
		public readonly List<MtlTexture> Pool = [];
		public bool UsedThisFrame;
		public int IdleFrames;

		public bool Matches(int width, int height, Mtl.PixelFormat format) => Width == width && Height == height && Format == format;
	}

	private readonly List<SizeClass> _classes = [];
	private int _width;
	private int _height;
	private Mtl.PixelFormat _format;
	private SizeClass? _current; // the class matching _width/_height/_format, found on the first Acquire after Configure

	/// <summary>Start a frame: release each size that has gone <see cref="RetireAfterIdleFrames"/> frames without layering.</summary>
	public void BeginFrame()
	{
		for (var i = _classes.Count - 1; i >= 0; i--)
		{
			var size = _classes[i];
			if (size.UsedThisFrame)
			{
				size.UsedThisFrame = false;
				size.IdleFrames = 0;
				continue;
			}
			if (++size.IdleFrames < RetireAfterIdleFrames)
				continue;

			Release(size.Pool);
			_classes.RemoveAt(i);
			if (ReferenceEquals(_current, size))
				_current = null;
		}
	}

	/// <summary>
	/// Bind the pool to the size and format of the pass about to draw a list. Targets of other sizes are kept for the lists
	/// that draw at those sizes. Allocates nothing: a list that opens no layer never makes a size's pool.
	/// </summary>
	public void Configure(int width, int height, Mtl.PixelFormat format)
	{
		if (width == _width && height == _height && format == _format)
			return;
		(_width, _height, _format) = (width, height, format);
		_current = null;
	}

	/// <summary>The target at the configured size and nesting depth <paramref name="depth"/>, from 0, made on first use.</summary>
	public nint Acquire(int depth)
	{
		var size = _current ??= FindOrAddClass();
		size.UsedThisFrame = true;
		var pool = size.Pool;
		while (pool.Count <= depth)
		{
			var descriptor = MtlTextureDescriptor.Create(Mtl.TextureType.Type2D, size.Format, size.Width, size.Height,
				Mtl.TextureUsage.RenderTarget | Mtl.TextureUsage.ShaderRead, Mtl.StorageMode.Private);
			var texture = device.NewTexture(descriptor);
			descriptor.Release();
			ObjC.SetLabel(texture.Handle, "draw-list layer");
			pool.Add(texture);
		}
		return pool[depth].Handle;
	}

	private SizeClass FindOrAddClass()
	{
		foreach (var size in _classes)
		{
			if (size.Matches(_width, _height, _format))
				return size;
		}
		var added = new SizeClass(_width, _height, _format);
		_classes.Add(added);
		return added;
	}

	private static void Release(List<MtlTexture> pool)
	{
		foreach (var target in pool)
			target.Release();
		pool.Clear();
	}

	public void Dispose()
	{
		foreach (var size in _classes)
			Release(size.Pool);
		_classes.Clear();
		_current = null;
	}
}
