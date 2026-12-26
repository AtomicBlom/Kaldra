namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>An owned <c>MTLTextureDescriptor</c>. Released with <see cref="Release"/> once the texture is made.</summary>
internal readonly struct MtlTextureDescriptor(nint handle)
{
	private static readonly nint DescriptorClass = ObjC.Class("MTLTextureDescriptor");
	private static readonly nint SelSetTextureType = ObjC.Selector("setTextureType:");
	private static readonly nint SelSetPixelFormat = ObjC.Selector("setPixelFormat:");
	private static readonly nint SelSetWidth = ObjC.Selector("setWidth:");
	private static readonly nint SelSetHeight = ObjC.Selector("setHeight:");
	private static readonly nint SelSetDepth = ObjC.Selector("setDepth:");
	private static readonly nint SelSetMipmapLevelCount = ObjC.Selector("setMipmapLevelCount:");
	private static readonly nint SelSetSampleCount = ObjC.Selector("setSampleCount:");
	private static readonly nint SelSetArrayLength = ObjC.Selector("setArrayLength:");
	private static readonly nint SelSetUsage = ObjC.Selector("setUsage:");
	private static readonly nint SelSetStorageMode = ObjC.Selector("setStorageMode:");

	public nint Handle { get; } = handle;

	public static MtlTextureDescriptor Create(Mtl.TextureType type, Mtl.PixelFormat format, int width, int height, Mtl.TextureUsage usage, Mtl.StorageMode storage)
	{
		var descriptor = new MtlTextureDescriptor(ObjC.AllocInit(DescriptorClass));
		ObjC.SendVoid(descriptor.Handle, SelSetTextureType, (nuint)type);
		ObjC.SendVoid(descriptor.Handle, SelSetPixelFormat, (nuint)format);
		ObjC.SendVoid(descriptor.Handle, SelSetWidth, (nuint)width);
		ObjC.SendVoid(descriptor.Handle, SelSetHeight, (nuint)height);
		ObjC.SendVoid(descriptor.Handle, SelSetUsage, (nuint)usage);
		ObjC.SendVoid(descriptor.Handle, SelSetStorageMode, (nuint)storage);
		return descriptor;
	}

	public void SetMipLevels(int count) => ObjC.SendVoid(Handle, SelSetMipmapLevelCount, (nuint)count);

	public void SetSampleCount(int count) => ObjC.SendVoid(Handle, SelSetSampleCount, (nuint)count);

	public void SetArrayLength(int length) => ObjC.SendVoid(Handle, SelSetArrayLength, (nuint)length);

	public void SetDepth(int depth) => ObjC.SendVoid(Handle, SelSetDepth, (nuint)depth);

	public void Release() => ObjC.Release(Handle);
}
