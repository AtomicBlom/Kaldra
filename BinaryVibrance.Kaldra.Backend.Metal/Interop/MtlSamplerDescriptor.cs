namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>An owned <c>MTLSamplerDescriptor</c>. Released with <see cref="Release"/> once the sampler is made.</summary>
internal readonly struct MtlSamplerDescriptor(nint handle)
{
	private static readonly nint DescriptorClass = ObjC.Class("MTLSamplerDescriptor");
	private static readonly nint SelSetMinFilter = ObjC.Selector("setMinFilter:");
	private static readonly nint SelSetMagFilter = ObjC.Selector("setMagFilter:");
	private static readonly nint SelSetMipFilter = ObjC.Selector("setMipFilter:");
	private static readonly nint SelSetSAddress = ObjC.Selector("setSAddressMode:");
	private static readonly nint SelSetTAddress = ObjC.Selector("setTAddressMode:");
	private static readonly nint SelSetRAddress = ObjC.Selector("setRAddressMode:");
	private static readonly nint SelSetCompare = ObjC.Selector("setCompareFunction:");

	public nint Handle { get; } = handle;

	public static MtlSamplerDescriptor Create(bool linear, Mtl.SamplerAddressMode address)
	{
		var descriptor = new MtlSamplerDescriptor(ObjC.AllocInit(DescriptorClass));
		var filter = linear ? Mtl.SamplerMinMagFilter.Linear : Mtl.SamplerMinMagFilter.Nearest;
		ObjC.SendVoid(descriptor.Handle, SelSetMinFilter, (nuint)filter);
		ObjC.SendVoid(descriptor.Handle, SelSetMagFilter, (nuint)filter);
		ObjC.SendVoid(descriptor.Handle, SelSetMipFilter, (nuint)(linear ? Mtl.SamplerMipFilter.Linear : Mtl.SamplerMipFilter.Nearest));
		ObjC.SendVoid(descriptor.Handle, SelSetSAddress, (nuint)address);
		ObjC.SendVoid(descriptor.Handle, SelSetTAddress, (nuint)address);
		ObjC.SendVoid(descriptor.Handle, SelSetRAddress, (nuint)address);
		return descriptor;
	}

	public void SetCompare(Mtl.CompareFunction function) => ObjC.SendVoid(Handle, SelSetCompare, (nuint)function);

	public void Release() => ObjC.Release(Handle);
}
