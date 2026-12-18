namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// An <c>id&lt;MTLCommandBuffer&gt;</c>. A queue hands one back autoreleased: it lives until the frame's autorelease pool
/// drains unless it is retained, which the engine does to wait on it when its frame slot comes round again.
/// </summary>
internal readonly struct MtlCommandBuffer(nint handle)
{
	private static readonly nint SelCommandBuffer = ObjC.Selector("commandBuffer");
	private static readonly nint SelRenderEncoder = ObjC.Selector("renderCommandEncoderWithDescriptor:");
	private static readonly nint SelComputeEncoder = ObjC.Selector("computeCommandEncoder");
	private static readonly nint SelComputeEncoderWithDescriptor = ObjC.Selector("computeCommandEncoderWithDescriptor:");
	private static readonly nint SelBlitEncoder = ObjC.Selector("blitCommandEncoder");
	private static readonly nint SelPresentDrawable = ObjC.Selector("presentDrawable:");
	private static readonly nint SelCommit = ObjC.Selector("commit");
	private static readonly nint SelWaitUntilCompleted = ObjC.Selector("waitUntilCompleted");
	private static readonly nint SelStatus = ObjC.Selector("status");
	private static readonly nint SelError = ObjC.Selector("error");
	private static readonly nint SelPushDebugGroup = ObjC.Selector("pushDebugGroup:");
	private static readonly nint SelPopDebugGroup = ObjC.Selector("popDebugGroup");

	public nint Handle { get; } = handle;

	/// <summary>A new command buffer from <paramref name="queue"/>, autoreleased.</summary>
	public static MtlCommandBuffer From(nint queue) => new(ObjC.Send(queue, SelCommandBuffer));

	public MtlRenderEncoder RenderEncoder(MtlRenderPass pass) => new(ObjC.Send(Handle, SelRenderEncoder, pass.Handle));

	public MtlComputeEncoder ComputeEncoder() => new(ObjC.Send(Handle, SelComputeEncoder));

	public MtlComputeEncoder ComputeEncoder(MtlComputePass pass) => new(ObjC.Send(Handle, SelComputeEncoderWithDescriptor, pass.Handle));

	public MtlBlitEncoder BlitEncoder() => new(ObjC.Send(Handle, SelBlitEncoder));

	public void Present(nint drawable) => ObjC.SendVoid(Handle, SelPresentDrawable, drawable);

	public void Commit() => ObjC.SendVoid(Handle, SelCommit);

	public void WaitUntilCompleted() => ObjC.SendVoid(Handle, SelWaitUntilCompleted);

	public Mtl.CommandBufferStatus Status => (Mtl.CommandBufferStatus)ObjC.SendUInt(Handle, SelStatus);

	/// <summary>Why the GPU failed this command buffer, once its status is <see cref="Mtl.CommandBufferStatus.Error"/>.</summary>
	public string ErrorDescription => ObjC.Describe(ObjC.Send(Handle, SelError));

	/// <summary>Open a named group around the encoders that follow, as Xcode's frame capture shows it. The string is
	/// one the caller keeps, so naming a group allocates nothing per frame.</summary>
	public void PushDebugGroup(nint nsString) => ObjC.SendVoid(Handle, SelPushDebugGroup, nsString);

	public void PopDebugGroup() => ObjC.SendVoid(Handle, SelPopDebugGroup);
}
