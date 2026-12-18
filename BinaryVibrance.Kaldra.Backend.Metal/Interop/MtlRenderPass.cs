namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// An <c>MTLRenderPassDescriptor</c>: a render pass's attachments and what happens to each at its start and end. Made
/// autoreleased per pass, inside the frame's autorelease pool.
/// </summary>
internal readonly struct MtlRenderPass(nint handle)
{
	private static readonly nint SelRenderPassDescriptor = ObjC.Selector("renderPassDescriptor");
	private static readonly nint SelColorAttachments = ObjC.Selector("colorAttachments");
	private static readonly nint SelDepthAttachment = ObjC.Selector("depthAttachment");
	private static readonly nint SelObjectAtIndex = ObjC.Selector("objectAtIndexedSubscript:");
	private static readonly nint DescriptorClass = ObjC.Class("MTLRenderPassDescriptor");

	public nint Handle { get; } = handle;

	/// <summary>A new, empty pass, autoreleased.</summary>
	public static MtlRenderPass Create() => new(ObjC.Send(DescriptorClass, SelRenderPassDescriptor));

	public Attachment Color(int index) => new(ObjC.Send(ObjC.Send(Handle, SelColorAttachments), SelObjectAtIndex, (nuint)index));

	public Attachment Depth => new(ObjC.Send(Handle, SelDepthAttachment));

	/// <summary>One attachment of a render pass: colour (<c>MTLRenderPassColorAttachmentDescriptor</c>) or depth.</summary>
	internal readonly unsafe struct Attachment(nint handle)
	{
		private static readonly nint SelSetTexture = ObjC.Selector("setTexture:");
		private static readonly nint SelSetSlice = ObjC.Selector("setSlice:");
		private static readonly nint SelSetLoadAction = ObjC.Selector("setLoadAction:");
		private static readonly nint SelSetStoreAction = ObjC.Selector("setStoreAction:");
		private static readonly nint SelSetClearColor = ObjC.Selector("setClearColor:");
		private static readonly nint SelSetClearDepth = ObjC.Selector("setClearDepth:");
		private static readonly nint SelSetResolveTexture = ObjC.Selector("setResolveTexture:");

		public nint Handle { get; } = handle;

		public void SetTexture(nint texture) => ObjC.SendVoid(Handle, SelSetTexture, texture);

		public void SetSlice(int slice) => ObjC.SendVoid(Handle, SelSetSlice, (nuint)slice);

		public void SetLoadAction(Mtl.LoadAction action) => ObjC.SendVoid(Handle, SelSetLoadAction, (nuint)action);

		public void SetStoreAction(Mtl.StoreAction action) => ObjC.SendVoid(Handle, SelSetStoreAction, (nuint)action);

		public void SetClearColor(Mtl.ClearColor color) =>
			((delegate* unmanaged<nint, nint, Mtl.ClearColor, void>)ObjC.MsgSend)(Handle, SelSetClearColor, color);

		public void SetClearDepth(double depth) => ObjC.SendVoid(Handle, SelSetClearDepth, depth);

		public void SetResolveTexture(nint texture) => ObjC.SendVoid(Handle, SelSetResolveTexture, texture);
	}
}
