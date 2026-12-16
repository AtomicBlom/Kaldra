using Silk.NET.Vulkan;
using GraphState = BinaryVibrance.Kaldra.Graph.ResourceState;

namespace BinaryVibrance.Kaldra.Backend.Vulkan;

/// <summary>
/// Concretises the Execute layer's backend-neutral <see cref="GraphState"/> into the Vulkan triple a
/// <c>vkCmdPipelineBarrier2</c> image memory barrier needs: the image <b>layout</b>, the
/// <b>pipeline-stage</b> scope, and the <b>access</b> scope (synchronization2). A transition's
/// <see cref="BinaryVibrance.Kaldra.Graph.ResourceTransition.From"/> supplies the barrier's old layout + source
/// stage/access; its <see cref="BinaryVibrance.Kaldra.Graph.ResourceTransition.To"/> supplies the new layout + destination
/// scope. This table is exactly the layout/stage/access knowledge kept out of BinaryVibrance.Kaldra.Graph
/// so a second backend can map the same states its own way.
/// </summary>
internal static class VulkanStateMapping
{
	/// <summary>The Vulkan layout/stage/access a resource state corresponds to.</summary>
	public readonly record struct Scope(ImageLayout Layout, PipelineStageFlags2 Stage, AccessFlags2 Access);

	/// <summary>Map a logical resource state to its Vulkan layout + synchronisation scope.</summary>
	public static Scope For(GraphState state) => state switch
	{
		// No prior contents; nothing to wait on. Not enough for a swapchain image, whose first barrier follows its
		// acquire: VulkanEngine.PresentTargetSourceScope.
		GraphState.Undefined => new(ImageLayout.Undefined, PipelineStageFlags2.TopOfPipeBit, AccessFlags2.None),

		// Colour render target. Read included so a Load/blend (read-modify-write) is covered.
		GraphState.ColorAttachment => new(
			ImageLayout.ColorAttachmentOptimal,
			PipelineStageFlags2.ColorAttachmentOutputBit,
			AccessFlags2.ColorAttachmentWriteBit | AccessFlags2.ColorAttachmentReadBit),

		// Depth render target being written (depth test + write).
		GraphState.DepthAttachment => new(
			ImageLayout.DepthAttachmentOptimal,
			PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit,
			AccessFlags2.DepthStencilAttachmentWriteBit | AccessFlags2.DepthStencilAttachmentReadBit),

		// Depth bound read-only as an attachment (test against existing depth, no write).
		GraphState.DepthReadOnly => new(
			ImageLayout.DepthReadOnlyOptimal,
			PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit,
			AccessFlags2.DepthStencilAttachmentReadBit),

		// Sampled in a shader (the .Samples consumer). Covers both fragment (fullscreen/lighting) and compute
		// (the auto-exposure reduction samples lit) so the transition makes the read visible to either stage.
		GraphState.ShaderRead => new(
			ImageLayout.ShaderReadOnlyOptimal,
			PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit,
			AccessFlags2.ShaderSampledReadBit),

		// Compute storage image (read-write). Unused until the first compute pass, but defined for completeness.
		GraphState.Storage => new(
			ImageLayout.General,
			PipelineStageFlags2.ComputeShaderBit,
			AccessFlags2.ShaderStorageReadBit | AccessFlags2.ShaderStorageWriteBit),

		// A buffer read as vertex-attribute input (GPU particles). Buffers have no layout — the layout field
		// is ignored for the buffer memory barrier the executor emits; only the stage/access scope matters.
		GraphState.VertexInput => new(
			ImageLayout.Undefined,
			PipelineStageFlags2.VertexAttributeInputBit,
			AccessFlags2.VertexAttributeReadBit),

		// A buffer read as draw arguments. Read by the command processor rather than a shader stage, which is its own
		// pipeline stage — waiting on vertex input instead would let the fetch of the counts race the compute that
		// wrote them.
		GraphState.IndirectArgument => new(
			ImageLayout.Undefined,
			PipelineStageFlags2.DrawIndirectBit,
			AccessFlags2.IndirectCommandReadBit),

		// Source of a copy out of the frame — the g.Readback copy-to-buffer, and a frame capture.
		GraphState.CopySource => new(
			ImageLayout.TransferSrcOptimal,
			PipelineStageFlags2.AllTransferBit,
			AccessFlags2.TransferReadBit),

		// Terminal: hand the image to the presentation engine.
		GraphState.Present => new(ImageLayout.PresentSrcKhr, PipelineStageFlags2.BottomOfPipeBit, AccessFlags2.None),

		_ => throw new VulkanException($"No Vulkan scope mapping for resource state {state}."),
	};

	/// <summary>
	/// Map a logical resource state to the scope of a buffer barrier. As <see cref="For"/>, except that a buffer in
	/// <see cref="GraphState.ShaderRead"/> is read as a structured buffer (<c>.Reads</c> of a GPU buffer) rather than
	/// sampled, so its access is a storage read, from the vertex stage as well as the fragment and compute ones. The
	/// layout is meaningless for a buffer and ignored.
	/// </summary>
	public static Scope ForBuffer(GraphState state) => state == GraphState.ShaderRead
		? new(
			ImageLayout.Undefined,
			PipelineStageFlags2.VertexShaderBit | PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit,
			AccessFlags2.ShaderStorageReadBit)
		: For(state);
}
