using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// One command buffer that every update of a texture in use blits from, committed ahead of the next frame's and never
/// waited on. Metal tracks hazards between the command buffers of one queue, so the blits run after the frames already
/// submitted that sample a texture and before the passes of the frame that follows.
/// <para>
/// The batch before is waited for when the next one opens, which uses its staging again. By then it has long run: it went
/// to the queue a frame ago, behind only the frame that the next one's slot waits for anyway. The exception is an app that
/// stages more than <see cref="StagingBlocks{T}"/> has room for: its batch is committed part-way and the next one waits for
/// it, which bounds the memory the updates take.
/// </para>
/// </summary>
internal sealed class MetalUploadBatch : IDisposable
{
	// A blit asks an offset that is a multiple of the texel size; this is what every other upload here is aligned to.
	private const int Alignment = 256;

	private readonly nint _queue;
	private readonly StagingBlocks<MtlBuffer> _staging;

	// The open batch and its one encoder, and the last batch committed: each retained, and zero when there is none.
	private MtlCommandBuffer _open;
	private MtlBlitEncoder _blit;
	private MtlCommandBuffer _committed;

	public MetalUploadBatch(MtlDevice device, nint queue)
	{
		_queue = queue;
		_staging = new StagingBlocks<MtlBuffer>(() => MakeBlock(device), static block => block.Release());
	}

	/// <summary>
	/// Copy tightly packed texels into part of one image of a texture on the GPU's timeline, as many rows at a time as are
	/// staged in one piece: <paramref name="slice"/> is its array layer or cube face, <paramref name="z"/> how deep into a
	/// volume it is. The command buffer keeps the texture alive until it has run, so it may be released after this.
	/// </summary>
	public void Write(MtlTexture texture, int level, int slice, int z, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var rowBytes = texels.Length / region.Height;
		var most = StagingBlocks<MtlBuffer>.BlockBytes / rowBytes;
		for (var row = 0; row < region.Height; row += most)
		{
			var rows = Math.Min(most, region.Height - row);
			var piece = texels.Slice(row * rowBytes, rows * rowBytes);
			if (!_staging.HasRoom(piece.Length, Alignment))
				Flush();
			Open(); // first, since that is what frees the blocks of the batch before
			var (block, offset) = _staging.Reserve(piece.Length, Alignment);
			block.Write(piece, offset);
			_blit.CopyToTexture(block.Handle, offset, rowBytes, region with { Y = region.Y + row, Height = rows }, texture.Handle, slice, z, level);
		}
	}

	/// <summary>Commit whatever has been recorded, without waiting. When nothing has, take back the staging of a batch
	/// that has run.</summary>
	public void Flush()
	{
		_staging.Age();
		if (_open.Handle == 0)
		{
			if (_committed.Handle != 0 && _committed.Status >= Mtl.CommandBufferStatus.Completed)
				Reclaim();
			return;
		}

		var pool = ObjC.PushPool();
		EndEncoding();
		_open.Commit();
		ObjC.PopPool(pool);
		(_committed, _open) = (_open, default);
		_staging.Submitted();
	}

	/// <summary>Commit whatever has been recorded and wait until it has run.</summary>
	public void Finish()
	{
		Flush();
		Reclaim();
	}

	private void Open()
	{
		if (_open.Handle != 0)
			return;

		Reclaim();
		// Metal hands both back autoreleased, and this may be called outside any pool.
		var pool = ObjC.PushPool();
		_open = new MtlCommandBuffer(ObjC.Retain(MtlCommandBuffer.From(_queue).Handle));
		_blit = new MtlBlitEncoder(ObjC.Retain(_open.BlitEncoder().Handle));
		ObjC.PopPool(pool);
	}

	private void EndEncoding()
	{
		_blit.End();
		ObjC.Release(_blit.Handle);
		_blit = default;
	}

	// Take back the staging of the last batch committed, waiting for it if it somehow has not run yet.
	private void Reclaim()
	{
		if (_committed.Handle == 0)
			return;

		_committed.WaitUntilCompleted();
		if (_committed.Status == Mtl.CommandBufferStatus.Error)
			KaldraLog.Error($"[metal] Texture updates failed on the GPU: {_committed.ErrorDescription}");
		ObjC.Release(_committed.Handle);
		_committed = default;
		_staging.Completed();
	}

	private static MtlBuffer MakeBlock(MtlDevice device)
	{
		var buffer = device.NewBuffer(StagingBlocks<MtlBuffer>.BlockBytes, Mtl.ResourceOptions.StorageModeShared);
		ObjC.SetLabel(buffer.Handle, "texture updates");
		return buffer;
	}

	public void Dispose()
	{
		// Anything recorded but not committed never reaches the GPU. Metal still asks for its encoder to be ended.
		if (_open.Handle != 0)
		{
			EndEncoding();
			ObjC.Release(_open.Handle);
			_open = default;
		}
		Reclaim();
		_staging.FreeAll();
	}
}
