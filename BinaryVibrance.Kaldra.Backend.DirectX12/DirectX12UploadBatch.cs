using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Graph;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace BinaryVibrance.Kaldra.Backend.DirectX12;

/// <summary>
/// One command list that every resource upload records into, executed once and never waited on.
/// <para>
/// Each <c>CreateTexture</c> used to reset its own allocator and list, execute it alone, and block on a fence until
/// the GPU had finished — a full round trip per texture. Loading a scene's worth of assets meant dozens of them;
/// streaming one texture mid-gameplay meant stalling the frame that asked for it.
/// </para>
/// <para>
/// <b>Why no wait is needed.</b> Uploads are drained at the top of a frame, so this list is executed on the graphics
/// queue before that frame's own list, and command lists on one D3D12 queue complete in submission order. Each
/// upload ends by transitioning its resource to <c>PixelShaderResource</c>, so the frame's draws see a finished
/// texture in the right state without the CPU waiting for anything.
/// </para>
/// <para>
/// The fence exists only to know when the staging may be used again, and it is checked one batch late — by the
/// time a frame's uploads are flushed, the previous frame's copies have long finished, so the wait costs nothing in
/// the steady state while remaining correct if they somehow have not.
/// </para>
/// <para>
/// The exception is a load that stages more than <see cref="StagingBlocks{T}"/> has room for. The batch is then executed
/// part-way and the next one waits for it, which bounds the memory a load takes; the copies still reach the queue in the
/// order they were recorded.
/// </para>
/// </summary>
internal sealed unsafe class DirectX12UploadBatch : IDisposable
{
	// Where in a buffer a texture's copy may start (D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT). A buffer's may start anywhere.
	private const int Alignment = 512;

	private readonly DirectX12Context _ctx;
	private readonly StagingBlocks<DirectX12StagingBlock> _staging;
	private ComPtr<ID3D12CommandAllocator> _allocator;
	private ComPtr<ID3D12GraphicsCommandList> _cmd;
	private ComPtr<ID3D12Fence> _fence;
	private readonly nint _fenceEvent;
	private ulong _fenceValue;
	private ulong _submittedValue;

	private bool _recording;
	private bool _submitted;

	public DirectX12UploadBatch(DirectX12Context ctx)
	{
		_ctx = ctx;
		_staging = new StagingBlocks<DirectX12StagingBlock>(MakeBlock, static block => block.Buffer.Dispose());
		SilkMarshal.ThrowHResult(_ctx.Device.CreateCommandAllocator(CommandListType.Direct, out ComPtr<ID3D12CommandAllocator> madeAllocator));
		_allocator = madeAllocator;
		SilkMarshal.ThrowHResult(_ctx.Device.CreateCommandList(0, CommandListType.Direct, _allocator, default(ComPtr<ID3D12PipelineState>), out ComPtr<ID3D12GraphicsCommandList> madeCmd));
		_cmd = madeCmd;
		SilkMarshal.ThrowHResult(_cmd.Close());
		SilkMarshal.ThrowHResult(_ctx.Device.CreateFence(0, FenceFlags.None, out ComPtr<ID3D12Fence> madeFence));
		_fence = madeFence;
		_fenceEvent = CreateEventW(0, 0, 0, 0);
		if (_fenceEvent == 0)
			throw new InvalidOperationException("DirectX12: CreateEvent failed for the upload-batch fence.");
	}

	/// <summary>The command list to record copies and transitions into, opening the batch if it is not already open.
	/// Every upload in one drain shares it. Ask again after <see cref="Stage"/>, which may have executed the batch and
	/// opened the next.</summary>
	public ComPtr<ID3D12GraphicsCommandList> Recorder()
	{
		if (_recording)
			return _cmd;

		ReclaimStaging(); // the allocator cannot be reset while a submission still reads what it recorded
		SilkMarshal.ThrowHResult(_allocator.Reset());
		SilkMarshal.ThrowHResult(_cmd.Reset(_allocator, default(ComPtr<ID3D12PipelineState>)));
		_recording = true;
		return _cmd;
	}

	/// <summary>
	/// Room for <paramref name="bytes"/>, at most a staging block of them, where the GPU can copy them from: fill it, then
	/// record that copy into <see cref="Recorder"/>. Out of room, it executes the batch first and waits for the blocks to
	/// come free.
	/// </summary>
	/// <param name="bytes">How many.</param>
	/// <param name="buffer">What to copy from.</param>
	/// <param name="offset">Where in it the room starts, as a texture's copy needs it aligned.</param>
	public Span<byte> Stage(int bytes, out ComPtr<ID3D12Resource> buffer, out ulong offset)
	{
		if (!_staging.HasRoom(bytes, Alignment))
			Flush();
		Recorder(); // opened first, since that is what frees the blocks of the batch before
		var (block, start) = _staging.Reserve(bytes, Alignment);
		(buffer, offset) = (block.Buffer, (ulong)start);
		return new Span<byte>((byte*)block.Mapped + start, bytes);
	}

	/// <summary>Execute whatever has been recorded, without waiting. When nothing has, take back the staging of a batch
	/// that has run.</summary>
	public void Flush()
	{
		_staging.Age();
		if (!_recording)
		{
			if (_submitted && _fence.GetCompletedValue() >= _submittedValue)
				ReclaimStaging();
			return;
		}

		SilkMarshal.ThrowHResult(_cmd.Close());
		_recording = false;

		var list = (ID3D12CommandList*)_cmd.Handle;
		_ctx.GraphicsQueue.ExecuteCommandLists(1, &list);

		_fenceValue++;
		SilkMarshal.ThrowHResult(_ctx.GraphicsQueue.Signal(_fence, _fenceValue));
		_submittedValue = _fenceValue;
		_submitted = true;
		_staging.Submitted();
	}

	// Take back the staging of the last executed batch, waiting for its fence if it somehow has not signalled yet.
	private void ReclaimStaging()
	{
		if (!_submitted)
			return;

		if (_fence.GetCompletedValue() < _submittedValue)
		{
			SilkMarshal.ThrowHResult(_fence.SetEventOnCompletion(_submittedValue, (void*)_fenceEvent));
			WaitForSingleObject(_fenceEvent, 0xFFFFFFFF);
		}
		_submitted = false;
		_staging.Completed();
	}

	private DirectX12StagingBlock MakeBlock()
	{
		var heapProps = new HeapProperties { Type = HeapType.Upload, CPUPageProperty = CpuPageProperty.Unknown, MemoryPoolPreference = MemoryPool.Unknown, CreationNodeMask = 1, VisibleNodeMask = 1 };
		var desc = new ResourceDesc
		{
			Dimension = ResourceDimension.Buffer,
			Alignment = 0,
			Width = StagingBlocks<DirectX12StagingBlock>.BlockBytes,
			Height = 1,
			DepthOrArraySize = 1,
			MipLevels = 1,
			Format = Silk.NET.DXGI.Format.FormatUnknown,
			SampleDesc = new Silk.NET.DXGI.SampleDesc { Count = 1, Quality = 0 },
			Layout = TextureLayout.LayoutRowMajor,
			Flags = ResourceFlags.None,
		};
		ComPtr<ID3D12Resource> buffer = default;
		SilkMarshal.ThrowHResult(_ctx.Device.CreateCommittedResource(
			&heapProps, HeapFlags.None, &desc, ResourceStates.GenericRead, (ClearValue*)null, out buffer));

		void* mapped;
		var noRead = new Silk.NET.Direct3D12.Range { Begin = 0, End = 0 };
		SilkMarshal.ThrowHResult(buffer.Map(0, &noRead, &mapped));
		return new DirectX12StagingBlock(buffer, (nint)mapped);
	}

	public void Dispose()
	{
		// Anything still recorded but unexecuted has no GPU work behind it, so what it staged is as free as the rest.
		if (_recording)
		{
			_cmd.Close();
			_recording = false;
		}
		ReclaimStaging();
		_staging.FreeAll();
		if (_fenceEvent != 0)
			CloseHandle(_fenceEvent);
		_cmd.Dispose();
		_allocator.Dispose();
		_fence.Dispose();
	}

	[DllImport("kernel32", SetLastError = true)]
	private static extern nint CreateEventW(nint lpEventAttributes, int bManualReset, int bInitialState, nint lpName);

	[DllImport("kernel32", SetLastError = true)]
	private static extern uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

	[DllImport("kernel32", SetLastError = true)]
	private static extern int CloseHandle(nint hObject);
}
