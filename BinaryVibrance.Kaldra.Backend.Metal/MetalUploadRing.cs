using BinaryVibrance.Kaldra.Backend.Metal.Interop;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// Per-frame CPU data the GPU reads once (CPU instance streams, draw-list geometry, bone palettes, blocks too big for
/// <c>set*Bytes</c>), bump-allocated from one shared buffer per frame slot. A slot's buffer is rewritten only once the
/// engine has waited for the frame that last read it, so a write never lands under the GPU. A frame that outgrows its
/// buffer moves to a bigger one; the command buffer already holds a reference to the old one for the draws encoded
/// against it, so dropping ours frees it once those have run.
/// </summary>
internal sealed class MetalUploadRing : IDisposable
{
	// Every offset is a multiple of this: Metal asks constant-buffer offsets of 256 on some Mac GPUs, and the vertex and
	// storage reads are content with less.
	private const int Alignment = 256;

	private readonly MtlDevice _device;
	private readonly string _label;
	private readonly MtlBuffer[] _buffers;
	private int _slot;
	private int _head;

	public MetalUploadRing(MtlDevice device, int slots, int initialBytes, string label)
	{
		_device = device;
		_label = label;
		_buffers = new MtlBuffer[slots];
		for (var i = 0; i < slots; i++)
			_buffers[i] = Make(initialBytes);
	}

	/// <summary>Start frame slot <paramref name="slot"/>'s writes from the beginning of its buffer.</summary>
	public void Begin(int slot)
	{
		_slot = slot;
		_head = 0;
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
			var grown = Make(Math.Max(buffer.Length * 2, length + Alignment));
			buffer.Release();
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
	}
}
