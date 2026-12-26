using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>An <c>id&lt;MTLBlitCommandEncoder&gt;</c>: copies between textures and buffers on the GPU's timeline.</summary>
internal readonly unsafe struct MtlBlitEncoder(nint handle)
{
	private static readonly nint SelCopyTextureToBuffer = ObjC.Selector(
		"copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:destinationOffset:destinationBytesPerRow:destinationBytesPerImage:");
	private static readonly nint SelCopyBufferToTexture = ObjC.Selector(
		"copyFromBuffer:sourceOffset:sourceBytesPerRow:sourceBytesPerImage:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:");
	private static readonly nint SelEndEncoding = ObjC.Selector("endEncoding");

	public nint Handle { get; } = handle;

	/// <summary>Copy rows from a buffer into part of one image of a texture: <paramref name="slice"/> is its array layer or cube
	/// face, <paramref name="z"/> how deep into a volume it is.</summary>
	public void CopyToTexture(nint buffer, int offset, int bytesPerRow, in TextureRegion region, nint texture, int slice, int z, int level)
	{
		var size = new Mtl.Size((nuint)region.Width, (nuint)region.Height, 1);
		var origin = new Mtl.Size((nuint)region.X, (nuint)region.Y, (nuint)z);
		((delegate* unmanaged<nint, nint, nint, nuint, nuint, nuint, Mtl.Size, nint, nuint, nuint, Mtl.Size, void>)ObjC.MsgSend)(
			Handle, SelCopyBufferToTexture, buffer, (nuint)offset, (nuint)bytesPerRow, (nuint)(bytesPerRow * region.Height), size, texture, (nuint)slice, (nuint)level, origin);
	}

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
