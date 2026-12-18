using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The graph's <c>g.Readback</c> targets (<see cref="BinaryVibrance.Kaldra.Core.Hosting.IEngine.Read"/>): each frame copies
/// each one into its frame slot's shared buffer at the end of the frame, and once the engine has waited for that frame,
/// the bytes go to <c>StoreReadback</c>. A read sees the frame two before the one being recorded, as on the other backends.
/// </summary>
internal sealed partial class MetalEngine
{
	private sealed class ReadbackTarget
	{
		public required int Id;
		public required int Width;
		public required int Height;
		public required int BytesPerRow;
		public required MtlBuffer[] Buffers; // one per frame slot
		public required bool[] Copied;       // whether the slot's frame copied into its buffer
	}

	private readonly List<ReadbackTarget> _readbacks = [];

	// A buffer per frame slot for each target, at its size now: after a resize, made again. The layer's drawables are
	// framebuffer-only, which lets Metal keep them in a form only a render pass can use, unless the graph reads the
	// backbuffer back: a blit cannot copy from a framebuffer-only texture.
	private void RebuildReadbacks()
	{
		ReleaseReadbacks();
		if (Graph is null || _transients is null)
			return;
		var readsBackbuffer = false;
		foreach (var target in Graph.ReadbackTargets)
		{
			ref var texture = ref _transients.Texture(target.Id);
			readsBackbuffer |= texture.IsBackbuffer;
			var bytesPerRow = texture.Width * target.Format.BytesPerTexel;
			var buffers = new MtlBuffer[FrameSlots];
			for (var i = 0; i < FrameSlots; i++)
			{
				buffers[i] = _device.NewBuffer(bytesPerRow * texture.Height, Mtl.ResourceOptions.StorageModeShared);
				ObjC.SetLabel(buffers[i].Handle, target.Name + " readback");
			}
			_readbacks.Add(new ReadbackTarget
			{
				Id = target.Id,
				Width = texture.Width,
				Height = texture.Height,
				BytesPerRow = bytesPerRow,
				Buffers = buffers,
				Copied = new bool[FrameSlots],
			});
		}
		_layer.SetFramebufferOnly(!readsBackbuffer);
	}

	private void ReleaseReadbacks()
	{
		foreach (var target in _readbacks)
			foreach (var buffer in target.Buffers)
				buffer.Release();
		_readbacks.Clear();
	}

	protected override void RecordReadback()
	{
		if (_readbacks.Count == 0)
			return;
		var blit = _commandBuffer.BlitEncoder();
		foreach (var target in _readbacks)
		{
			blit.CopyToBuffer(_transients!.SampledTexture(target.Id), target.Width, target.Height, target.Buffers[_slot].Handle, target.BytesPerRow);
			target.Copied[_slot] = true;
		}
		blit.End();
	}

	// The slot's frame has finished: what it copied is the latest each target has.
	private unsafe void DeliverReadbacks(int slot)
	{
		foreach (var target in _readbacks)
		{
			if (!target.Copied[slot])
				continue;
			target.Copied[slot] = false;
			var buffer = target.Buffers[slot];
			StoreReadback(target.Id, new ReadOnlySpan<byte>(buffer.Contents, target.BytesPerRow * target.Height));
		}
	}
}
