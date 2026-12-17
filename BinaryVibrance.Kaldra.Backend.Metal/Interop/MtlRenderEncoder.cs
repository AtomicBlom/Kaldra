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

	public void End() => ObjC.SendVoid(Handle, SelEndEncoding);
}
