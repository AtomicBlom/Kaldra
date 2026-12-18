namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>An <c>id&lt;MTLTexture&gt;</c>.</summary>
internal readonly unsafe struct MtlTexture(nint handle)
{
	private static readonly nint SelReplaceRegion = ObjC.Selector("replaceRegion:mipmapLevel:slice:withBytes:bytesPerRow:bytesPerImage:");

	private static readonly nint SelIsFramebufferOnly = ObjC.Selector("isFramebufferOnly");

	public nint Handle { get; } = handle;

	/// <summary>Write one 2D level of a CPU-visible (shared) texture. Unordered with the GPU: the caller makes sure no
	/// frame in flight reads it.</summary>
	public void Replace(int level, int slice, int width, int height, ReadOnlySpan<byte> texels, int bytesPerRow)
	{
		var region = new Mtl.Region(0, 0, 0, (nuint)width, (nuint)height, 1);
		fixed (byte* p = texels)
			((delegate* unmanaged<nint, nint, Mtl.Region, nuint, nuint, byte*, nuint, nuint, void>)ObjC.MsgSend)(
				Handle, SelReplaceRegion, region, (nuint)level, (nuint)slice, p, (nuint)bytesPerRow, (nuint)(bytesPerRow * height));
	}

	/// <summary>Whether the texture can only be drawn into: a layer's drawable is, unless the layer was told otherwise. A
	/// blit can't copy out of one.</summary>
	public bool IsFramebufferOnly => ((delegate* unmanaged<nint, nint, byte>)ObjC.MsgSend)(Handle, SelIsFramebufferOnly) != 0;

	public void Release() => ObjC.Release(Handle);
}
