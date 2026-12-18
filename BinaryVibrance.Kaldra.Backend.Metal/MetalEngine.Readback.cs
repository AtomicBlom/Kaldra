using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Graph;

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
	// backbuffer back: a blit cannot copy from a framebuffer-only texture, so each frame then asks the present target
	// for a readable one.
	private void RebuildReadbacks()
	{
		ReleaseReadbacks();
		_readsBackbuffer = false;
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
		_readsBackbuffer = readsBackbuffer;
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

	// A requested capture copies the backbuffer into a shared buffer at the frame's tail, after the readbacks; the file is
	// written once the frame has been submitted and has completed (WriteCapture).
	private void RecordCapture()
	{
		if (_capturePath is null)
			return;
		var bytesPerRow = _width * CaptureWriter.BytesPerPixel(CaptureLayout);
		_captureBuffer = _device.NewBuffer(bytesPerRow * _height, Mtl.ResourceOptions.StorageModeShared);
		ObjC.SetLabel(_captureBuffer.Handle, "capture");
		var blit = _commandBuffer.BlitEncoder();
		blit.CopyToBuffer(_backbuffer, _width, _height, _captureBuffer.Handle, bytesPerRow);
		blit.End();
	}

	// The frame just committed copied its backbuffer out for a capture: wait for it, then write the file. A capture is a
	// one-off, so the wait for this one frame is worth it, as it is on the other backends.
	private unsafe void WriteCapture(string path)
	{
		try
		{
			_commandBuffer.WaitUntilCompleted();
			if (_commandBuffer.Status == Mtl.CommandBufferStatus.Error)
			{
				KaldraLog.Error($"[metal] The captured frame failed on the GPU, so no capture was written: {_commandBuffer.ErrorDescription}");
				return;
			}
			var bytesPerRow = _width * CaptureWriter.BytesPerPixel(CaptureLayout);
			CaptureWriter.Write(path, CaptureLayout, _width, _height, new ReadOnlySpan<byte>(_captureBuffer.Contents, bytesPerRow * _height), bytesPerRow);
		}
		finally
		{
			ReleaseCaptureBuffer();
			_capturePath = null;
			CapturePath = null;
		}
	}

	private void ReleaseCaptureBuffer()
	{
		if (_captureBuffer.Handle != 0)
			_captureBuffer.Release();
		_captureBuffer = default;
	}
}
