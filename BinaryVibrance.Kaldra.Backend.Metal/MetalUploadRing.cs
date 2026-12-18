using BinaryVibrance.Kaldra.Backend.Metal.Interop;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// Per-frame CPU data the GPU reads once (CPU instance streams, draw-list geometry, bone palettes, blocks too big for
/// <c>set*Bytes</c>), bump-allocated from one shared buffer per frame slot. A slot's buffer is rewritten only once the
/// engine has waited for the frame that last read it, so a write never lands under the GPU. A frame that outgrows its
/// buffer moves to a bigger one, which the slot keeps; the old one is held until the slot comes round again, because a
/// handle already given out for it may not have been encoded yet.
/// <para>
/// Releasing a retired buffer is safe only because nothing in the backend is keyed by a buffer's handle: Metal binds per
/// draw, with no descriptor sets to cache. A released object's address can go to the next object made, so a cache keyed
/// by handle could resolve to a different buffer, and would need the ring's buffers kept for the engine's life instead.
/// </para>
/// </summary>
internal sealed class MetalUploadRing : IDisposable
{
	// Every offset is a multiple of this: Metal asks constant-buffer offsets of 256 on some Mac GPUs, and the vertex and
	// storage reads are content with less.
	private const int Alignment = 256;

	private readonly MtlDevice _device;
	private readonly string _label;
	private readonly MtlBuffer[] _buffers;
	// Each slot's buffers that a frame grew out of. A handle Reserve gave out may not be encoded yet (a draw list's vertices
	// wait while its indices are written), so the old buffer stays alive until the slot's frame has finished on the GPU.
	private readonly List<MtlBuffer>[] _retired;
	private int _slot;
	private int _head;

	public MetalUploadRing(MtlDevice device, int slots, int initialBytes, string label)
	{
		_device = device;
		_label = label;
		_buffers = new MtlBuffer[slots];
		_retired = new List<MtlBuffer>[slots];
		for (var i = 0; i < slots; i++)
		{
			_buffers[i] = Make(initialBytes);
			_retired[i] = [];
		}
	}

	/// <summary>
	/// Start frame slot <paramref name="slot"/>'s writes from the beginning of its buffer, once the engine has waited for the
	/// frame that last used the slot, and let go of any buffer that frame grew out of.
	/// </summary>
	public void Begin(int slot)
	{
		_slot = slot;
		_head = 0;
		var retired = _retired[slot];
		foreach (var buffer in retired)
			buffer.Release();
		retired.Clear();
	}

	/// <summary>Copy <paramref name="bytes"/> in, returning the buffer and the offset they start at.</summary>
	public (nint Buffer, int Offset) Write(ReadOnlySpan<byte> bytes)
	{
		var (buffer, offset) = Reserve(bytes.Length);
		new MtlBuffer(buffer).Write(bytes, offset);
		return (buffer, offset);
	}

	/// <summary>Room for <paramref name="length"/> bytes, which the caller fills before the frame is committed.</summary>
	public (nint Buffer, int Offset) Reserve(int length)
	{
		var buffer = _buffers[_slot];
		var offset = (_head + Alignment - 1) & ~(Alignment - 1);
		if (offset + length > buffer.Length)
		{
			// The new buffer is made before the old one is retired. If Metal refuses it, the exception leaves the slot as it
			// was; retired first, the old buffer would be released at the slot's next Begin while the slot still used it.
			var grown = Make(Math.Max(buffer.Length * 2, length + Alignment));
			_retired[_slot].Add(buffer);
			buffer = _buffers[_slot] = grown;
			offset = 0;
		}
		_head = offset + length;
		return (buffer.Handle, offset);
	}

	private MtlBuffer Make(int bytes)
	{
		var buffer = _device.NewBuffer(bytes, Mtl.ResourceOptions.StorageModeShared);
		ObjC.SetLabel(buffer.Handle, _label);
		return buffer;
	}

	public void Dispose()
	{
		foreach (var buffer in _buffers)
			buffer.Release();
		foreach (var retired in _retired)
		{
			foreach (var buffer in retired)
				buffer.Release();
			retired.Clear();
		}
	}
}
