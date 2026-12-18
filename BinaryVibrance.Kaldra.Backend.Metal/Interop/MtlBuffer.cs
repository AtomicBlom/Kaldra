namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>An <c>id&lt;MTLBuffer&gt;</c>. A shared one is CPU-visible at <see cref="Contents"/>.</summary>
internal readonly unsafe struct MtlBuffer(nint handle)
{
	private static readonly nint SelContents = ObjC.Selector("contents");
	private static readonly nint SelLength = ObjC.Selector("length");

	public nint Handle { get; } = handle;

	public byte* Contents => (byte*)ObjC.Send(Handle, SelContents);

	public int Length => (int)ObjC.SendUInt(Handle, SelLength);

	/// <summary>Copy <paramref name="bytes"/> into a shared buffer at <paramref name="offset"/>.</summary>
	public void Write(ReadOnlySpan<byte> bytes, int offset = 0) => bytes.CopyTo(new Span<byte>(Contents + offset, bytes.Length));

	public void Release() => ObjC.Release(Handle);
}
