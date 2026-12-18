namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// An owned <c>id&lt;MTLCounterSampleBuffer&gt;</c> of the timestamp counter set, in shared storage: a pass descriptor
/// names it and the indices to sample into, and the CPU resolves the samples once the command buffer that took them has
/// completed.
/// </summary>
internal readonly unsafe struct MtlCounterSampleBuffer(nint handle)
{
	private static readonly nint SelResolveCounterRange = ObjC.Selector("resolveCounterRange:");
	private static readonly nint SelBytes = ObjC.Selector("bytes");
	private static readonly nint SelLength = ObjC.Selector("length");

	public nint Handle { get; } = handle;

	/// <summary>
	/// The <paramref name="count"/> samples from <paramref name="first"/> as timestamps, one 64-bit value each. The bytes
	/// are an autoreleased <c>NSData</c>, alive until the caller's autorelease pool drains. Empty when Metal resolves none.
	/// </summary>
	public ReadOnlySpan<ulong> Resolve(int first, int count)
	{
		if (count <= 0)
			return default;
		var data = ((delegate* unmanaged<nint, nint, Mtl.NSRange, nint>)ObjC.MsgSend)(
			Handle, SelResolveCounterRange, new Mtl.NSRange((nuint)first, (nuint)count));
		if (data == 0)
			return default;
		var length = (int)ObjC.SendUInt(data, SelLength);
		return new ReadOnlySpan<ulong>((void*)ObjC.Send(data, SelBytes), length / sizeof(ulong));
	}

	public void Release() => ObjC.Release(Handle);
}
