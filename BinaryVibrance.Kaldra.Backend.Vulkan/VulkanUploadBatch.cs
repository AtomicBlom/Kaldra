using BinaryVibrance.Kaldra.Graph;
using Silk.NET.Vulkan;
using VMASharp;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace BinaryVibrance.Kaldra.Backend.Vulkan;

/// <summary>
/// One command buffer that every resource upload records into, submitted once and never waited on.
/// <para>
/// Each <c>CreateTexture</c> / <c>CreateMesh</c> used to open its own one-shot command buffer, submit it, and block
/// on <c>vkQueueWaitIdle</c> — a full GPU drain per resource, and two per mesh, because vertices and indices were
/// copied separately. Loading a scene's worth of assets meant dozens of drains; streaming one texture mid-gameplay
/// meant stalling the frame that asked for it.
/// </para>
/// <para>
/// <b>Why no wait is needed.</b> Uploads are drained at the top of a frame, so this batch is submitted to the
/// graphics queue before that frame's own command buffer. Each upload ends with a barrier whose second scope covers
/// the reads that will consume it, and a barrier's synchronization scopes extend to commands in <em>later
/// submissions on the same queue</em> — so the copy is ordered before any draw that samples the result without the
/// CPU waiting for anything.
/// </para>
/// <para>
/// The fence exists only to know when the staging may be used again, and it is checked one batch late — by the
/// time a frame's uploads are flushed, the previous frame's copies have long finished, so the wait costs nothing in
/// the steady state while remaining correct if they somehow have not.
/// </para>
/// <para>
/// The exception is a load that stages more than <see cref="StagingBlocks{T}"/> has room for. The batch is then submitted
/// part-way and the next one waits for it, which bounds the memory a load takes; the copies still reach the queue in the
/// order they were recorded.
/// </para>
/// </summary>
internal sealed unsafe class VulkanUploadBatch : IDisposable
{
	// What a copy out of a buffer asks of the offset it starts at: a multiple of the texel size and of 4.
	private const int Alignment = 16;

	private readonly VulkanContext _ctx;
	private readonly Vk _vk;
	private readonly VulkanMemoryAllocator _allocator;
	private readonly CommandPool _pool;
	private readonly Fence _fence;
	private readonly StagingBlocks<VulkanStagingBlock> _staging;

	private CommandBuffer _cmd;
	private bool _recording;
	private bool _submitted;

	public VulkanUploadBatch(VulkanContext ctx, VulkanMemoryAllocator allocator, CommandPool pool)
	{
		_ctx = ctx;
		_vk = ctx.Vk;
		_allocator = allocator;
		_pool = pool;
		_staging = new StagingBlocks<VulkanStagingBlock>(MakeBlock, FreeBlock);
		FenceCreateInfo info = new() { SType = StructureType.FenceCreateInfo };
		_vk.CreateFence(_ctx.Device, in info, null, out _fence).Check("vkCreateFence");
	}

	/// <summary>The command buffer to record copies and layout transitions into, opening the batch if it is not
	/// already open. Every upload in one drain shares it. Ask again after <see cref="Stage"/>, which may have submitted
	/// the batch and opened the next.</summary>
	public CommandBuffer Recorder()
	{
		if (_recording)
			return _cmd;

		ReclaimStaging();
		if (_cmd.Handle == 0)
		{
			CommandBufferAllocateInfo allocInfo = new()
			{
				SType = StructureType.CommandBufferAllocateInfo,
				CommandPool = _pool,
				Level = CommandBufferLevel.Primary,
				CommandBufferCount = 1,
			};
			_vk.AllocateCommandBuffers(_ctx.Device, in allocInfo, out _cmd).Check("vkAllocateCommandBuffers");
		}
		CommandBufferBeginInfo begin = new()
		{
			SType = StructureType.CommandBufferBeginInfo,
			Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
		};
		_vk.BeginCommandBuffer(_cmd, in begin).Check("vkBeginCommandBuffer");
		_recording = true;
		return _cmd;
	}

	/// <summary>
	/// Put <paramref name="bytes"/>, at most a staging block of them, where the GPU can copy them from: record that copy
	/// into <see cref="Recorder"/> next. Out of room, it submits the batch first and waits for the blocks to come free.
	/// </summary>
	public (Buffer Buffer, ulong Offset) Stage(ReadOnlySpan<byte> bytes)
	{
		if (!_staging.HasRoom(bytes.Length, Alignment))
			Flush();
		Recorder(); // opened first, since that is what frees the blocks of the batch before
		var (block, offset) = _staging.Reserve(bytes.Length, Alignment);
		bytes.CopyTo(new Span<byte>((byte*)block.Mapped + offset, bytes.Length));
		return (block.Buffer, (ulong)offset);
	}

	/// <summary>Submit whatever has been recorded, without waiting. When nothing has, take back the staging of a batch
	/// that has run.</summary>
	public void Flush()
	{
		_staging.Age();
		if (!_recording)
		{
			if (_submitted && _vk.GetFenceStatus(_ctx.Device, _fence) == Result.Success)
				ReclaimStaging();
			return;
		}

		_vk.EndCommandBuffer(_cmd).Check("vkEndCommandBuffer");
		_recording = false;

		var cmd = _cmd;
		SubmitInfo submit = new()
		{
			SType = StructureType.SubmitInfo,
			CommandBufferCount = 1,
			PCommandBuffers = &cmd,
		};
		_vk.ResetFences(_ctx.Device, 1, in _fence).Check("vkResetFences");
		_vk.QueueSubmit(_ctx.GraphicsQueue, 1, in submit, _fence).Check("vkQueueSubmit");
		_submitted = true;
		_staging.Submitted();
	}

	// Take back the staging of the last submitted batch, waiting for its fence if it somehow has not signalled yet. Also
	// what makes the single command buffer reusable — it cannot be re-recorded while a submission still reads it.
	private void ReclaimStaging()
	{
		if (!_submitted)
			return;

		_vk.WaitForFences(_ctx.Device, 1, in _fence, true, ulong.MaxValue).Check("vkWaitForFences");
		_submitted = false;
		_staging.Completed();
	}

	private VulkanStagingBlock MakeBlock()
	{
		BufferCreateInfo info = new()
		{
			SType = StructureType.BufferCreateInfo,
			Size = StagingBlocks<VulkanStagingBlock>.BlockBytes,
			Usage = BufferUsageFlags.TransferSrcBit,
			SharingMode = SharingMode.Exclusive,
		};
		var buffer = _allocator.CreateBuffer(in info, new AllocationCreateInfo { Usage = MemoryUsage.CPU_Only }, out var allocation);
		return new VulkanStagingBlock(buffer, allocation, allocation.Map());
	}

	private void FreeBlock(VulkanStagingBlock block)
	{
		block.Allocation.Unmap();
		_vk.DestroyBuffer(_ctx.Device, block.Buffer, null);
		block.Allocation.Dispose();
	}

	public void Dispose()
	{
		// Anything still recorded but unsubmitted has no GPU work behind it, so what it staged is as free as the rest.
		if (_recording)
		{
			_vk.EndCommandBuffer(_cmd);
			_recording = false;
		}
		ReclaimStaging();
		_staging.FreeAll();
		if (_cmd.Handle != 0)
			_vk.FreeCommandBuffers(_ctx.Device, _pool, 1, in _cmd);
		_vk.DestroyFence(_ctx.Device, _fence, null);
	}
}
