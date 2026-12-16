using BinaryVibrance.Kaldra.Graph;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace BinaryVibrance.Kaldra.Backend.Vulkan;

internal sealed unsafe partial class VulkanEngine
{
	// The layout/stage/access the present target rests in once a frame's work is done. Windowed: the real
	// PresentSrcKhr (VK_KHR_swapchain is enabled there, so the layout is valid and the presentation engine expects
	// it). Offscreen: VK_KHR_swapchain was never enabled — there is no window to present to — so PresentSrcKhr
	// isn't even a valid layout value there (the validation layer rejects it: "requires the extension
	// VK_KHR_swapchain"). Rest in ColorAttachmentOptimal instead; the next frame's first transition already treats
	// the image as Undefined (discarding prior contents), so the exact resting layout doesn't otherwise matter.
	private VulkanStateMapping.Scope PresentRestScope =>
		_offscreen ? VulkanStateMapping.For(ResourceState.ColorAttachment) : VulkanStateMapping.For(ResourceState.Present);

	// Where the submit waits for the acquired swapchain image (SubmitFrame), and so where that image's first barrier has
	// to wait too. A layout transition is a write: unless the barrier's source stages include the semaphore's, the transition
	// can run before the presentation engine has let go of the image.
	private const PipelineStageFlags2 AcquireWaitStage = PipelineStageFlags2.ColorAttachmentOutputBit;

	// The source scope of a barrier on the present target. Undefined means nothing has used it this frame, so what its
	// barrier follows is the acquire.
	private static VulkanStateMapping.Scope PresentTargetSourceScope(ResourceState from)
	{
		var scope = VulkanStateMapping.For(from);
		return from == ResourceState.Undefined ? scope with { Stage = AcquireWaitStage } : scope;
	}

	// One frame's worth of pending barriers, grown on demand and reused — a pass's transitions are gathered here and
	// submitted together. Sized generously enough that a steady frame never grows them, because growing would
	// allocate on the hot path.
	private ImageMemoryBarrier2[] _imageBarriers = new ImageMemoryBarrier2[32];
	private BufferMemoryBarrier2[] _bufferBarriers = new BufferMemoryBarrier2[16];
	private int _imageBarrierCount;
	private int _bufferBarrierCount;

	/// <summary>
	/// Emit every transition in <paramref name="transitions"/> as a <em>single</em> pipeline barrier. A G-buffer
	/// hand-off is four or five transitions, and one barrier expressing all of them lets the driver resolve the
	/// stage/access dependency once instead of stalling five times over.
	/// <para>
	/// Batching is only sound because derivation folds a pass's accesses to one use per resource, so a pass never
	/// carries two transitions of the same resource — barriers inside one submission are unordered with respect to
	/// each other, and two on one resource would race.
	/// </para>
	/// </summary>
	private void EmitTransitions(CommandBuffer cmd, ReadOnlySpan<ResourceTransition> transitions)
	{
		_imageBarrierCount = 0;
		_bufferBarrierCount = 0;
		_resolveCount = 0;
		foreach (var transition in transitions)
			QueueTransition(transition);
		FlushBarriers(cmd);
		if (_resolveCount > 0)
			Resolve(cmd);
	}

	// The multisampled targets this batch resolves for sampling (their ids), between its barriers and the ones after
	private int[] _resolveIds = new int[8];
	private int _resolveCount;

	private void QueueTransition(ResourceTransition transition)
	{
		var id = transition.Resource.Id;
		if (!_bufferIds.Contains(id) && _transients!.Get(_currentFrame, id).Resolves)
		{
			QueueResolving(transition);
			return;
		}

		// Buffers have no layout — queue a buffer memory barrier scoped by the from/to stage+access. This is the
		// compute(StorageWrite) → vertex-input(VertexAttributeRead) hand-off for GPU particles.
		// A persistent buffer starts the frame in the state the last frame left it in (the plan, derived per frame, says
		// Undefined), so its first barrier waits on that frame's last use of it, as a persistent image's does below.
		if (_bufferIds.Contains(id))
		{
			var from = transition.From;
			if (_persistentIds.Contains(id))
			{
				if (from == ResourceState.Undefined && _persistentState.TryGetValue(id, out var left))
					from = left;
				_persistentState[id] = transition.To;
			}
			QueueBufferBarrier(_transients!.GetBuffer(_currentFrame, id), VulkanStateMapping.ForBuffer(from), VulkanStateMapping.ForBuffer(transition.To));
			return;
		}

		ref var image = ref _transients!.Get(_currentFrame, id);

		// Persistent resources survive across frames. The barrier plan, derived per-frame, thinks every
		// resource starts Undefined; for a persistent one that would discard the value the next frame's compute
		// needs to read. Substitute the real layout/state the previous frame left it in (tracked here), so the
		// transition preserves contents. First frame ever: no entry yet, so it stays Undefined (garbage, which
		// the exposure adaptation converges away from). The single shared image + in-order submission make the
		// resulting SHADER_READ→GENERAL barrier the cross-frame read/write hazard guard. The state belongs to the image, so
		// it is kept by the image's id: last frame's image of a history starts in the state it was left in as that frame's.
		var fromState = transition.From;
		if (_persistentIds.Contains(id))
		{
			var imageId = Histories.Image(id);
			if (fromState == ResourceState.Undefined && _persistentState.TryGetValue(imageId, out var carried))
				fromState = carried;
			_persistentState[imageId] = transition.To;
		}

		var src = image.IsBackbuffer ? PresentTargetSourceScope(fromState) : VulkanStateMapping.For(fromState);
		var dst = transition.To == ResourceState.Present ? PresentRestScope : VulkanStateMapping.For(transition.To);
		var srcStage = src.Stage;
		var srcAccess = src.Access;

		// Aliasing barrier: when a resource is born onto memory an earlier alias used this frame (an
		// Undefined→… transition for a non-first bucket member), the fresh-memory TopOfPipe source scope is
		// unsafe — the predecessor's GPU work on that memory may still be running. Widen the source scope to
		// "all prior commands / all memory" so this image's first write waits for the predecessor to finish.
		// (Conservative but correct; hand-offs are few. The Undefined old layout already discards the alias's
		// contents, which is exactly the aliasing semantic.)
		if (transition.From == ResourceState.Undefined && _aliasedHandoffIds.Contains(transition.Resource.Id))
		{
			srcStage = PipelineStageFlags2.AllCommandsBit;
			srcAccess = AccessFlags2.MemoryReadBit | AccessFlags2.MemoryWriteBit;
		}

		// Every layer moves together: a cube's faces share one layout, so one face's pass and a later sample of the whole
		// cube need no per-face bookkeeping.
		var range = new ImageSubresourceRange(image.Aspect, 0, 1, 0, image.Layers);
		QueueImageBarrier(image.Image, range, src.Layout, dst.Layout, srcStage, srcAccess, dst.Stage, dst.Access);
	}

	// A multisampled colour target that a pass samples. Its own image is only ever drawn into, so it rests as a colour
	// attachment; the graph taking it to ShaderRead is where it is resolved, into the image samplers read
	// (ResourceImage.SampledView): it goes to a transfer source and the resolve to a transfer destination here, the
	// resolve runs after this batch's barriers, and the barriers after it put each where it rests.
	private void QueueResolving(ResourceTransition transition)
	{
		ref var image = ref _transients!.Get(_currentFrame, transition.Resource.Id);
		var range = new ImageSubresourceRange(image.Aspect, 0, 1, 0, 1);
		var attachment = VulkanStateMapping.For(ResourceState.ColorAttachment);
		var drawn = transition.From == ResourceState.Undefined ? VulkanStateMapping.For(ResourceState.Undefined) : attachment;
		switch (transition.To)
		{
			case ResourceState.ColorAttachment:
				switch (transition.From)
				{
					// New: from nothing, after whatever last used its memory
					case ResourceState.Undefined:
						QueueImageBarrier(image.Image, range, ImageLayout.Undefined, attachment.Layout, PipelineStageFlags2.AllCommandsBit,
							AccessFlags2.MemoryReadBit | AccessFlags2.MemoryWriteBit, attachment.Stage, attachment.Access);
						break;
					// Drawn into by the pass before too: this pass's drawing, its load included, waits for that pass's, as
					// it would between any two passes drawing into one target. Nothing orders two render passes' attachment
					// accesses but a barrier.
					case ResourceState.ColorAttachment:
						QueueImageBarrier(image.Image, range, attachment.Layout, attachment.Layout, attachment.Stage, attachment.Access,
							attachment.Stage, attachment.Access);
						break;
					// Sampled since: the resolve read it, and the barrier after the resolve (Resolve) already put it back to
					// an attachment with this pass's drawing waiting on that read, so there is nothing left to order.
					case ResourceState.ShaderRead:
						break;
					default:
						throw new VulkanException($"'{transition.Resource.Name}' is multisampled and is resolved only to be sampled; the graph takes it from {transition.From}.");
				}
				return;
			case ResourceState.ShaderRead:
				QueueImageBarrier(image.Image, range, drawn.Layout, ImageLayout.TransferSrcOptimal, drawn.Stage, drawn.Access,
					PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
				// What the resolve held before is overwritten whole; it waits only for whatever last sampled it
				QueueImageBarrier(image.Resolve, range, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
					PipelineStageFlags2.AllCommandsBit, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
				if (_resolveCount == _resolveIds.Length)
					Array.Resize(ref _resolveIds, _resolveIds.Length * 2);
				_resolveIds[_resolveCount++] = transition.Resource.Id;
				return;
			default:
				throw new VulkanException($"'{transition.Resource.Name}' is multisampled and is resolved only to be sampled; the graph takes it to {transition.To}.");
		}
	}

	// Each target queued by QueueResolving resolved into its sampled image, then the sampled image made readable and the
	// target an attachment again
	private void Resolve(CommandBuffer cmd)
	{
		var read = VulkanStateMapping.For(ResourceState.ShaderRead);
		var attachment = VulkanStateMapping.For(ResourceState.ColorAttachment);
		for (var k = 0; k < _resolveCount; k++)
		{
			ref var image = ref _transients!.Get(_currentFrame, _resolveIds[k]);
			var layers = new ImageSubresourceLayers(image.Aspect, 0, 0, 1);
			var region = new ImageResolve(layers, default, layers, default, new Extent3D(image.Extent.Width, image.Extent.Height, 1));
			_vk.CmdResolveImage(cmd, image.Image, ImageLayout.TransferSrcOptimal, image.Resolve, ImageLayout.TransferDstOptimal, 1, in region);
			var range = new ImageSubresourceRange(image.Aspect, 0, 1, 0, 1);
			QueueImageBarrier(image.Resolve, range, ImageLayout.TransferDstOptimal, read.Layout, PipelineStageFlags2.AllTransferBit,
				AccessFlags2.TransferWriteBit, read.Stage, read.Access);
			QueueImageBarrier(image.Image, range, ImageLayout.TransferSrcOptimal, attachment.Layout, PipelineStageFlags2.AllTransferBit,
				AccessFlags2.TransferReadBit, attachment.Stage, attachment.Access);
		}
		_resolveCount = 0;
		FlushBarriers(cmd);
	}

	private void QueueImageBarrier(
		Image image, ImageSubresourceRange range,
		ImageLayout oldLayout, ImageLayout newLayout,
		PipelineStageFlags2 srcStage, AccessFlags2 srcAccess,
		PipelineStageFlags2 dstStage, AccessFlags2 dstAccess)
	{
		if (_imageBarrierCount == _imageBarriers.Length)
			Array.Resize(ref _imageBarriers, _imageBarriers.Length * 2);

		_imageBarriers[_imageBarrierCount++] = new ImageMemoryBarrier2
		{
			SType = StructureType.ImageMemoryBarrier2,
			SrcStageMask = srcStage,
			SrcAccessMask = srcAccess,
			DstStageMask = dstStage,
			DstAccessMask = dstAccess,
			OldLayout = oldLayout,
			NewLayout = newLayout,
			SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
			DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
			Image = image,
			SubresourceRange = range,
		};
	}

	// A buffer memory barrier (no layout) for the storage→vertex hand-off of a GPU-particle buffer.
	private void QueueBufferBarrier(Buffer buffer, VulkanStateMapping.Scope from, VulkanStateMapping.Scope to)
	{
		if (_bufferBarrierCount == _bufferBarriers.Length)
			Array.Resize(ref _bufferBarriers, _bufferBarriers.Length * 2);

		_bufferBarriers[_bufferBarrierCount++] = new BufferMemoryBarrier2
		{
			SType = StructureType.BufferMemoryBarrier2,
			SrcStageMask = from.Stage,
			SrcAccessMask = from.Access,
			DstStageMask = to.Stage,
			DstAccessMask = to.Access,
			SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
			DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
			Buffer = buffer,
			Offset = 0,
			Size = Vk.WholeSize,
		};
	}

	// Image and buffer barriers ride the same DependencyInfo: they describe one dependency between the same pair of
	// scopes, so splitting them into two submissions would be two stalls where the hardware needs one.
	private void FlushBarriers(CommandBuffer cmd)
	{
		if (_imageBarrierCount == 0 && _bufferBarrierCount == 0)
			return;

		fixed (ImageMemoryBarrier2* images = _imageBarriers)
		fixed (BufferMemoryBarrier2* buffers = _bufferBarriers)
		{
			DependencyInfo dependency = new()
			{
				SType = StructureType.DependencyInfo,
				ImageMemoryBarrierCount = (uint)_imageBarrierCount,
				PImageMemoryBarriers = _imageBarrierCount > 0 ? images : null,
				BufferMemoryBarrierCount = (uint)_bufferBarrierCount,
				PBufferMemoryBarriers = _bufferBarrierCount > 0 ? buffers : null,
			};
			_vk.CmdPipelineBarrier2(cmd, in dependency);
		}
		_imageBarrierCount = 0;
		_bufferBarrierCount = 0;
	}
}
