namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// An <c>MTLComputePassDescriptor</c>: how a compute encoder is opened when it samples timestamps. Otherwise as a plain
/// compute encoder, its dispatches serial. Made autoreleased per pass, inside the frame's autorelease pool.
/// </summary>
internal readonly struct MtlComputePass(nint handle)
{
	private static readonly nint DescriptorClass = ObjC.Class("MTLComputePassDescriptor");
	private static readonly nint SelComputePassDescriptor = ObjC.Selector("computePassDescriptor");
	private static readonly nint SelSampleBufferAttachments = ObjC.Selector("sampleBufferAttachments");
	private static readonly nint SelObjectAtIndex = ObjC.Selector("objectAtIndexedSubscript:");
	private static readonly nint SelSetSampleBuffer = ObjC.Selector("setSampleBuffer:");
	private static readonly nint SelSetStartOfEncoderSampleIndex = ObjC.Selector("setStartOfEncoderSampleIndex:");
	private static readonly nint SelSetEndOfEncoderSampleIndex = ObjC.Selector("setEndOfEncoderSampleIndex:");

	public nint Handle { get; } = handle;

	/// <summary>A new pass, autoreleased.</summary>
	public static MtlComputePass Create() => new(ObjC.Send(DescriptorClass, SelComputePassDescriptor));

	/// <summary>
	/// Sample the GPU's timestamp into <paramref name="sampleBuffer"/> as the encoder starts and as it ends, each at its
	/// index, or not at all at <see cref="Mtl.CounterDontSample"/>.
	/// </summary>
	public void SampleTimestamps(nint sampleBuffer, nuint start, nuint end)
	{
		var attachment = ObjC.Send(ObjC.Send(Handle, SelSampleBufferAttachments), SelObjectAtIndex, (nuint)0);
		ObjC.SendVoid(attachment, SelSetSampleBuffer, sampleBuffer);
		ObjC.SendVoid(attachment, SelSetStartOfEncoderSampleIndex, start);
		ObjC.SendVoid(attachment, SelSetEndOfEncoderSampleIndex, end);
	}
}
