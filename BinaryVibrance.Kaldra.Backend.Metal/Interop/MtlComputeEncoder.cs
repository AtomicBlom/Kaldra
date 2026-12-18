namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// An <c>id&lt;MTLComputeCommandEncoder&gt;</c>: one compute pass's dispatches. Buffers, textures and samplers are bound
/// at the indices the kernel's reflection gives them, each kind numbered from 0.
/// </summary>
internal readonly unsafe struct MtlComputeEncoder(nint handle)
{
	private static readonly nint SelSetPipeline = ObjC.Selector("setComputePipelineState:");
	private static readonly nint SelSetBuffer = ObjC.Selector("setBuffer:offset:atIndex:");
	private static readonly nint SelSetBytes = ObjC.Selector("setBytes:length:atIndex:");
	private static readonly nint SelSetTexture = ObjC.Selector("setTexture:atIndex:");
	private static readonly nint SelSetSampler = ObjC.Selector("setSamplerState:atIndex:");
	private static readonly nint SelDispatch = ObjC.Selector("dispatchThreadgroups:threadsPerThreadgroup:");
	private static readonly nint SelEndEncoding = ObjC.Selector("endEncoding");

	public nint Handle { get; } = handle;

	public void SetPipeline(nint pipelineState) => ObjC.SendVoid(Handle, SelSetPipeline, pipelineState);

	public void SetBuffer(nint buffer, int offset, int index) => ObjC.SendVoid(Handle, SelSetBuffer, buffer, (nuint)offset, (nuint)index);

	/// <summary>Copy up to 4 KB of constants straight into the command stream, at a buffer index.</summary>
	public void SetBytes(ReadOnlySpan<byte> bytes, int index)
	{
		fixed (byte* p = bytes)
			((delegate* unmanaged<nint, nint, byte*, nuint, nuint, void>)ObjC.MsgSend)(Handle, SelSetBytes, p, (nuint)bytes.Length, (nuint)index);
	}

	public void SetTexture(nint texture, int index) => ObjC.SendVoid(Handle, SelSetTexture, texture, (nuint)index);

	public void SetSampler(nint sampler, int index) => ObjC.SendVoid(Handle, SelSetSampler, sampler, (nuint)index);

	/// <summary>Run <paramref name="groups"/> threadgroups of <paramref name="threadsPerGroup"/> threads each.</summary>
	public void Dispatch(Mtl.Size groups, Mtl.Size threadsPerGroup) =>
		((delegate* unmanaged<nint, nint, Mtl.Size, Mtl.Size, void>)ObjC.MsgSend)(Handle, SelDispatch, groups, threadsPerGroup);

	public void End() => ObjC.SendVoid(Handle, SelEndEncoding);
}
