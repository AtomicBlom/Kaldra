namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// An owned <c>MTLRenderPipelineDescriptor</c>: the shaders, attachment formats, blending and sample count a render
/// pipeline is made from. Released with <see cref="Release"/> once the pipeline is made.
/// </summary>
internal readonly struct MtlPipelineDescriptor(nint handle)
{
	private static readonly nint DescriptorClass = ObjC.Class("MTLRenderPipelineDescriptor");
	private static readonly nint SelSetVertexFunction = ObjC.Selector("setVertexFunction:");
	private static readonly nint SelSetFragmentFunction = ObjC.Selector("setFragmentFunction:");
	private static readonly nint SelSetVertexDescriptor = ObjC.Selector("setVertexDescriptor:");
	private static readonly nint SelColorAttachments = ObjC.Selector("colorAttachments");
	private static readonly nint SelObjectAtIndex = ObjC.Selector("objectAtIndexedSubscript:");
	private static readonly nint SelSetDepthFormat = ObjC.Selector("setDepthAttachmentPixelFormat:");
	private static readonly nint SelSetRasterSampleCount = ObjC.Selector("setRasterSampleCount:");
	private static readonly nint SelSetAlphaToCoverage = ObjC.Selector("setAlphaToCoverageEnabled:");
	private static readonly nint SelSetPixelFormat = ObjC.Selector("setPixelFormat:");
	private static readonly nint SelSetBlendingEnabled = ObjC.Selector("setBlendingEnabled:");
	private static readonly nint SelSetSourceRgb = ObjC.Selector("setSourceRGBBlendFactor:");
	private static readonly nint SelSetDestinationRgb = ObjC.Selector("setDestinationRGBBlendFactor:");
	private static readonly nint SelSetRgbOperation = ObjC.Selector("setRgbBlendOperation:");
	private static readonly nint SelSetSourceAlpha = ObjC.Selector("setSourceAlphaBlendFactor:");
	private static readonly nint SelSetDestinationAlpha = ObjC.Selector("setDestinationAlphaBlendFactor:");
	private static readonly nint SelSetAlphaOperation = ObjC.Selector("setAlphaBlendOperation:");

	public nint Handle { get; } = handle;

	public static MtlPipelineDescriptor Create() => new(ObjC.AllocInit(DescriptorClass));

	public void SetVertexFunction(nint function) => ObjC.SendVoid(Handle, SelSetVertexFunction, function);

	public void SetFragmentFunction(nint function) => ObjC.SendVoid(Handle, SelSetFragmentFunction, function);

	public void SetVertexDescriptor(nint vertexDescriptor) => ObjC.SendVoid(Handle, SelSetVertexDescriptor, vertexDescriptor);

	public void SetDepthFormat(Mtl.PixelFormat format) => ObjC.SendVoid(Handle, SelSetDepthFormat, (nuint)format);

	public void SetSampleCount(int samples) => ObjC.SendVoid(Handle, SelSetRasterSampleCount, (nuint)samples);

	public void SetAlphaToCoverage(bool enabled) => ObjC.SendVoid(Handle, SelSetAlphaToCoverage, enabled);

	/// <summary>Colour attachment <paramref name="index"/>'s format, and the one blend equation every attachment shares:
	/// <c>source × srcFactor + destination × dstFactor</c> on colour and alpha alike, or none.</summary>
	public void SetColor(int index, Mtl.PixelFormat format, bool blend, Mtl.BlendFactor source, Mtl.BlendFactor destination)
	{
		var attachment = ObjC.Send(ObjC.Send(Handle, SelColorAttachments), SelObjectAtIndex, (nuint)index);
		ObjC.SendVoid(attachment, SelSetPixelFormat, (nuint)format);
		ObjC.SendVoid(attachment, SelSetBlendingEnabled, blend);
		if (!blend)
			return;
		ObjC.SendVoid(attachment, SelSetSourceRgb, (nuint)source);
		ObjC.SendVoid(attachment, SelSetDestinationRgb, (nuint)destination);
		ObjC.SendVoid(attachment, SelSetRgbOperation, (nuint)Mtl.BlendOperation.Add);
		ObjC.SendVoid(attachment, SelSetSourceAlpha, (nuint)source);
		ObjC.SendVoid(attachment, SelSetDestinationAlpha, (nuint)destination);
		ObjC.SendVoid(attachment, SelSetAlphaOperation, (nuint)Mtl.BlendOperation.Add);
	}

	public void Release() => ObjC.Release(Handle);
}
