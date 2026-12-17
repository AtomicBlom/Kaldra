namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>An <c>id&lt;MTLBlitCommandEncoder&gt;</c>: copies between textures and buffers on the GPU's timeline.</summary>
internal readonly unsafe struct MtlBlitEncoder(nint handle)
{
	private static readonly nint SelCopyTextureToBuffer = ObjC.Selector(
		"copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:destinationOffset:destinationBytesPerRow:destinationBytesPerImage:");
	private static readonly nint SelEndEncoding = ObjC.Selector("endEncoding");

	public nint Handle { get; } = handle;

	/// <summary>Copy a whole 2D texture level into a buffer, row by row.</summary>
	public void CopyToBuffer(nint texture, int width, int height, nint buffer, int bytesPerRow)
	{
		var origin = new Mtl.Size(0, 0, 0);
		var size = new Mtl.Size((nuint)width, (nuint)height, 1);
		((delegate* unmanaged<nint, nint, nint, nuint, nuint, Mtl.Size, Mtl.Size, nint, nuint, nuint, nuint, void>)ObjC.MsgSend)(
			Handle, SelCopyTextureToBuffer, texture, 0, 0, origin, size, buffer, 0, (nuint)bytesPerRow, (nuint)(bytesPerRow * height));
	}

	public void End() => ObjC.SendVoid(Handle, SelEndEncoding);
}
