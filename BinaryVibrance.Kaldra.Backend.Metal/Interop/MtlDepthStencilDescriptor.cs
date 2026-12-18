namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>An owned <c>MTLDepthStencilDescriptor</c>. Released with <see cref="Release"/> once the state is made.</summary>
internal readonly struct MtlDepthStencilDescriptor(nint handle)
{
	private static readonly nint DescriptorClass = ObjC.Class("MTLDepthStencilDescriptor");
	private static readonly nint SelSetCompare = ObjC.Selector("setDepthCompareFunction:");
	private static readonly nint SelSetWrite = ObjC.Selector("setDepthWriteEnabled:");

	public nint Handle { get; } = handle;

	public static MtlDepthStencilDescriptor Create(Mtl.CompareFunction compare, bool write)
	{
		var descriptor = new MtlDepthStencilDescriptor(ObjC.AllocInit(DescriptorClass));
		ObjC.SendVoid(descriptor.Handle, SelSetCompare, (nuint)compare);
		ObjC.SendVoid(descriptor.Handle, SelSetWrite, write);
		return descriptor;
	}

	public void Release() => ObjC.Release(Handle);
}
