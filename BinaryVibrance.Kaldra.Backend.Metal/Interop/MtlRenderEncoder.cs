namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// An <c>id&lt;MTLRenderCommandEncoder&gt;</c>: one render pass's draws. Buffers, textures and samplers are bound per
/// stage, each kind numbered from 0, at the indices the shader's reflection gives them.
/// </summary>
internal readonly unsafe struct MtlRenderEncoder(nint handle)
{
	private static readonly nint SelSetPipeline = ObjC.Selector("setRenderPipelineState:");
	private static readonly nint SelSetDepthStencil = ObjC.Selector("setDepthStencilState:");
	private static readonly nint SelSetCullMode = ObjC.Selector("setCullMode:");
	private static readonly nint SelSetFrontFacing = ObjC.Selector("setFrontFacingWinding:");
	private static readonly nint SelSetDepthBias = ObjC.Selector("setDepthBias:slopeScale:clamp:");
	private static readonly nint SelSetViewport = ObjC.Selector("setViewport:");
	private static readonly nint SelSetScissor = ObjC.Selector("setScissorRect:");
	private static readonly nint SelSetVertexBytes = ObjC.Selector("setVertexBytes:length:atIndex:");
	private static readonly nint SelSetFragmentBytes = ObjC.Selector("setFragmentBytes:length:atIndex:");
	private static readonly nint SelSetVertexBuffer = ObjC.Selector("setVertexBuffer:offset:atIndex:");
	private static readonly nint SelSetFragmentBuffer = ObjC.Selector("setFragmentBuffer:offset:atIndex:");
	private static readonly nint SelSetVertexTexture = ObjC.Selector("setVertexTexture:atIndex:");
	private static readonly nint SelSetFragmentTexture = ObjC.Selector("setFragmentTexture:atIndex:");
	private static readonly nint SelSetVertexSampler = ObjC.Selector("setVertexSamplerState:atIndex:");
	private static readonly nint SelSetFragmentSampler = ObjC.Selector("setFragmentSamplerState:atIndex:");
	private static readonly nint SelDraw = ObjC.Selector("drawPrimitives:vertexStart:vertexCount:instanceCount:");
	private static readonly nint SelDrawIndexed = ObjC.Selector("drawIndexedPrimitives:indexCount:indexType:indexBuffer:indexBufferOffset:instanceCount:baseVertex:baseInstance:");
	private static readonly nint SelEndEncoding = ObjC.Selector("endEncoding");

	public nint Handle { get; } = handle;

	public void SetPipeline(nint pipelineState) => ObjC.SendVoid(Handle, SelSetPipeline, pipelineState);

	public void SetDepthStencil(nint depthStencilState) => ObjC.SendVoid(Handle, SelSetDepthStencil, depthStencilState);

	public void SetCullMode(Mtl.CullMode mode) => ObjC.SendVoid(Handle, SelSetCullMode, (nuint)mode);

	public void SetFrontFacing(Mtl.Winding winding) => ObjC.SendVoid(Handle, SelSetFrontFacing, (nuint)winding);

	public void SetDepthBias(float constant, float slope, float clamp) =>
		((delegate* unmanaged<nint, nint, float, float, float, void>)ObjC.MsgSend)(Handle, SelSetDepthBias, constant, slope, clamp);

	public void SetViewport(Mtl.Viewport viewport) =>
		((delegate* unmanaged<nint, nint, Mtl.Viewport, void>)ObjC.MsgSend)(Handle, SelSetViewport, viewport);

	public void SetScissor(Mtl.ScissorRect rect) =>
		((delegate* unmanaged<nint, nint, Mtl.ScissorRect, void>)ObjC.MsgSend)(Handle, SelSetScissor, rect);

	/// <summary>Copy up to 4 KB of constants straight into the command stream for the vertex stage, at a buffer index.</summary>
	public void SetVertexBytes(ReadOnlySpan<byte> bytes, int index)
	{
		fixed (byte* p = bytes)
			((delegate* unmanaged<nint, nint, byte*, nuint, nuint, void>)ObjC.MsgSend)(Handle, SelSetVertexBytes, p, (nuint)bytes.Length, (nuint)index);
	}

	/// <summary>Copy up to 4 KB of constants straight into the command stream for the fragment stage, at a buffer index.</summary>
	public void SetFragmentBytes(ReadOnlySpan<byte> bytes, int index)
	{
		fixed (byte* p = bytes)
			((delegate* unmanaged<nint, nint, byte*, nuint, nuint, void>)ObjC.MsgSend)(Handle, SelSetFragmentBytes, p, (nuint)bytes.Length, (nuint)index);
	}

	public void SetVertexBuffer(nint buffer, int offset, int index) => ObjC.SendVoid(Handle, SelSetVertexBuffer, buffer, (nuint)offset, (nuint)index);

	public void SetFragmentBuffer(nint buffer, int offset, int index) => ObjC.SendVoid(Handle, SelSetFragmentBuffer, buffer, (nuint)offset, (nuint)index);

	public void SetVertexTexture(nint texture, int index) => ObjC.SendVoid(Handle, SelSetVertexTexture, texture, (nuint)index);

	public void SetFragmentTexture(nint texture, int index) => ObjC.SendVoid(Handle, SelSetFragmentTexture, texture, (nuint)index);

	public void SetVertexSampler(nint sampler, int index) => ObjC.SendVoid(Handle, SelSetVertexSampler, sampler, (nuint)index);

	public void SetFragmentSampler(nint sampler, int index) => ObjC.SendVoid(Handle, SelSetFragmentSampler, sampler, (nuint)index);

	public void Draw(int vertexStart, int vertexCount, int instanceCount) =>
		((delegate* unmanaged<nint, nint, nuint, nuint, nuint, nuint, void>)ObjC.MsgSend)(Handle, SelDraw, (nuint)Mtl.PrimitiveType.Triangle, (nuint)vertexStart, (nuint)vertexCount, (nuint)instanceCount);

	public void DrawIndexed(int indexCount, Mtl.IndexType indexType, nint indexBuffer, int indexBufferOffset, int instanceCount, int baseVertex, int baseInstance) =>
		((delegate* unmanaged<nint, nint, nuint, nuint, nuint, nint, nuint, nuint, nint, nuint, void>)ObjC.MsgSend)(
			Handle, SelDrawIndexed, (nuint)Mtl.PrimitiveType.Triangle, (nuint)indexCount, (nuint)indexType, indexBuffer, (nuint)indexBufferOffset,
			(nuint)instanceCount, baseVertex, (nuint)baseInstance);

	private static readonly nint SelDrawIndexedIndirect = ObjC.Selector("drawIndexedPrimitives:indexType:indexBuffer:indexBufferOffset:indirectBuffer:indirectBufferOffset:");

	/// <summary>An indexed draw whose counts the GPU reads from <paramref name="arguments"/> at <paramref name="argumentsOffset"/>:
	/// index count, instance count, first index, base vertex and first instance, as Kaldra lays them out too.</summary>
	public void DrawIndexedIndirect(Mtl.IndexType indexType, nint indexBuffer, int indexBufferOffset, nint arguments, int argumentsOffset) =>
		((delegate* unmanaged<nint, nint, nuint, nuint, nint, nuint, nint, nuint, void>)ObjC.MsgSend)(
			Handle, SelDrawIndexedIndirect, (nuint)Mtl.PrimitiveType.Triangle, (nuint)indexType, indexBuffer, (nuint)indexBufferOffset, arguments, (nuint)argumentsOffset);

	private static readonly nint SelSetColorStoreAction = ObjC.Selector("setColorStoreAction:atIndex:");
	private static readonly nint SelSetDepthStoreAction = ObjC.Selector("setDepthStoreAction:");

	/// <summary>Decide colour attachment <paramref name="index"/>'s store action, which its pass left <see cref="Mtl.StoreAction.Unknown"/>.</summary>
	public void SetColorStoreAction(Mtl.StoreAction action, int index) => ObjC.SendVoid(Handle, SelSetColorStoreAction, (nint)action, (nuint)index);

	/// <summary>Decide the depth attachment's store action, which its pass left <see cref="Mtl.StoreAction.Unknown"/>.</summary>
	public void SetDepthStoreAction(Mtl.StoreAction action) => ObjC.SendVoid(Handle, SelSetDepthStoreAction, (nuint)action);

	public void End() => ObjC.SendVoid(Handle, SelEndEncoding);
}
