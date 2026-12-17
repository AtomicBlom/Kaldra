namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// An owned <c>MTLVertexDescriptor</c>: where each vertex attribute the shader reads with <c>[[attribute(n)]]</c> comes
/// from (a buffer index and an offset in it), and how each of those buffers steps, per vertex or per instance. Released
/// with <see cref="Release"/> once the pipeline it describes is made.
/// </summary>
internal readonly struct MtlVertexDescriptor(nint handle)
{
	private static readonly nint DescriptorClass = ObjC.Class("MTLVertexDescriptor");
	private static readonly nint SelAttributes = ObjC.Selector("attributes");
	private static readonly nint SelLayouts = ObjC.Selector("layouts");
	private static readonly nint SelObjectAtIndex = ObjC.Selector("objectAtIndexedSubscript:");
	private static readonly nint SelSetFormat = ObjC.Selector("setFormat:");
	private static readonly nint SelSetOffset = ObjC.Selector("setOffset:");
	private static readonly nint SelSetBufferIndex = ObjC.Selector("setBufferIndex:");
	private static readonly nint SelSetStride = ObjC.Selector("setStride:");
	private static readonly nint SelSetStepFunction = ObjC.Selector("setStepFunction:");
	private static readonly nint SelSetStepRate = ObjC.Selector("setStepRate:");

	public nint Handle { get; } = handle;

	public static MtlVertexDescriptor Create() => new(ObjC.AllocInit(DescriptorClass));

	/// <summary>Attribute <paramref name="attribute"/> reads <paramref name="format"/> at <paramref name="offset"/> in buffer <paramref name="bufferIndex"/>.</summary>
	public void SetAttribute(int attribute, Mtl.VertexFormat format, int offset, int bufferIndex)
	{
		var descriptor = ObjC.Send(ObjC.Send(Handle, SelAttributes), SelObjectAtIndex, (nuint)attribute);
		ObjC.SendVoid(descriptor, SelSetFormat, (nuint)format);
		ObjC.SendVoid(descriptor, SelSetOffset, (nuint)offset);
		ObjC.SendVoid(descriptor, SelSetBufferIndex, (nuint)bufferIndex);
	}

	/// <summary>Buffer <paramref name="bufferIndex"/> holds one element of <paramref name="stride"/> bytes per vertex, or per instance.</summary>
	public void SetLayout(int bufferIndex, int stride, Mtl.VertexStepFunction step)
	{
		var layout = ObjC.Send(ObjC.Send(Handle, SelLayouts), SelObjectAtIndex, (nuint)bufferIndex);
		ObjC.SendVoid(layout, SelSetStride, (nuint)stride);
		ObjC.SendVoid(layout, SelSetStepFunction, (nuint)step);
		ObjC.SendVoid(layout, SelSetStepRate, (nuint)1);
	}

	public void Release() => ObjC.Release(Handle);
}
