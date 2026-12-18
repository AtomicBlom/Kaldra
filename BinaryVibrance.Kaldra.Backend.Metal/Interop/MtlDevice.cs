using System.Runtime.InteropServices;

namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// An <c>id&lt;MTLDevice&gt;</c>: the GPU, and the factory for everything on it. What a <c>new…</c> method returns is
/// owned (retained once) and released by the caller with <see cref="ObjC.Release"/>.
/// </summary>
internal readonly unsafe struct MtlDevice(nint handle)
{
	private const string MetalFramework = "/System/Library/Frameworks/Metal.framework/Metal";

	private static readonly nint SelName = ObjC.Selector("name");
	private static readonly nint SelNewCommandQueue = ObjC.Selector("newCommandQueue");
	private static readonly nint SelNewLibraryWithSource = ObjC.Selector("newLibraryWithSource:options:error:");
	private static readonly nint SelNewFunctionWithName = ObjC.Selector("newFunctionWithName:");
	private static readonly nint SelNewRenderPipelineState = ObjC.Selector("newRenderPipelineStateWithDescriptor:error:");
	private static readonly nint SelNewComputePipelineState = ObjC.Selector("newComputePipelineStateWithFunction:error:");
	private static readonly nint SelNewTexture = ObjC.Selector("newTextureWithDescriptor:");
	private static readonly nint SelNewSamplerState = ObjC.Selector("newSamplerStateWithDescriptor:");
	private static readonly nint SelNewDepthStencilState = ObjC.Selector("newDepthStencilStateWithDescriptor:");
	private static readonly nint SelNewBufferWithLength = ObjC.Selector("newBufferWithLength:options:");
	private static readonly nint SelNewBufferWithBytes = ObjC.Selector("newBufferWithBytes:length:options:");
	private static readonly nint SelSupportsSampleCount = ObjC.Selector("supportsTextureSampleCount:");
	private static readonly nint SelSupportsFamily = ObjC.Selector("supportsFamily:");
	private static readonly nint SelSupportsCounterSampling = ObjC.Selector("supportsCounterSampling:");
	private static readonly nint SelCounterSets = ObjC.Selector("counterSets");
	private static readonly nint SelCount = ObjC.Selector("count");
	private static readonly nint SelObjectAtIndex = ObjC.Selector("objectAtIndex:");
	private static readonly nint SelIsEqualToString = ObjC.Selector("isEqualToString:");
	private static readonly nint SelNewCounterSampleBuffer = ObjC.Selector("newCounterSampleBufferWithDescriptor:error:");
	private static readonly nint SelSetCounterSet = ObjC.Selector("setCounterSet:");
	private static readonly nint SelSetSampleCount = ObjC.Selector("setSampleCount:");
	private static readonly nint SelSetStorageMode = ObjC.Selector("setStorageMode:");
	private static readonly nint SelSampleTimestamps = ObjC.Selector("sampleTimestamps:gpuTimestamp:");

	public nint Handle { get; } = handle;

	/// <summary>The system's default GPU, owned; null (a zero handle) where there is no Metal.</summary>
	public static MtlDevice CreateSystemDefault()
	{
		if (!NativeLibrary.TryLoad(MetalFramework, out var metal))
			return default;
		var create = (delegate* unmanaged<nint>)NativeLibrary.GetExport(metal, "MTLCreateSystemDefaultDevice");
		return new MtlDevice(create());
	}

	public string Name => ObjC.ToManaged(ObjC.Send(Handle, SelName)) ?? "Metal device";

	public nint NewCommandQueue() => ObjC.Send(Handle, SelNewCommandQueue);

	public bool SupportsTextureSampleCount(int count) => ObjC.SendBool(Handle, SelSupportsSampleCount, (nuint)count);

	public bool SupportsFamily(Mtl.GpuFamily family) => ObjC.SendBool(Handle, SelSupportsFamily, (nuint)(long)family);

	/// <summary>
	/// Whether the device samples with mirror-clamp-to-edge addressing: Apple GPUs from the Apple7 family (A14, M1) on, and
	/// every Mac GPU.
	/// </summary>
	public bool SupportsMirrorClampToEdge => SupportsFamily(Mtl.GpuFamily.Apple7) || SupportsFamily(Mtl.GpuFamily.Mac2);

	/// <summary>Whether the device samples its counters at <paramref name="point"/>; false on a system too old to say.</summary>
	public bool SupportsCounterSampling(Mtl.CounterSamplingPoint point) =>
		ObjC.RespondsTo(Handle, SelSupportsCounterSampling) && ObjC.SendBool(Handle, SelSupportsCounterSampling, (nuint)point);

	/// <summary>
	/// The device's timestamp counter set (<c>MTLCommonCounterSetTimestamp</c>), held by the device; zero when it has none.
	/// Call inside an autorelease pool.
	/// </summary>
	public nint TimestampCounterSet()
	{
		if (!ObjC.RespondsTo(Handle, SelCounterSets) || !NativeLibrary.TryLoad(MetalFramework, out var metal)
			|| !NativeLibrary.TryGetExport(metal, "MTLCommonCounterSetTimestamp", out var name))
			return 0;
		var timestamp = *(nint*)name; // the export is the address of the NSString constant
		var sets = ObjC.Send(Handle, SelCounterSets);
		if (sets == 0)
			return 0;
		var count = ObjC.SendUInt(sets, SelCount);
		for (nuint i = 0; i < count; i++)
		{
			var set = ObjC.Send(sets, SelObjectAtIndex, i);
			if (ObjC.SendBool(ObjC.Send(set, SelName), SelIsEqualToString, timestamp))
				return set;
		}
		return 0;
	}

	/// <summary>
	/// A counter sample buffer of <paramref name="sampleCount"/> samples of <paramref name="counterSet"/>, owned, in shared
	/// storage so the CPU resolves it; a zero handle, with Metal's reason in <paramref name="error"/>, when the device makes
	/// none.
	/// </summary>
	public MtlCounterSampleBuffer NewCounterSampleBuffer(nint counterSet, int sampleCount, string label, out string? error)
	{
		var descriptor = ObjC.AllocInit(ObjC.Class("MTLCounterSampleBufferDescriptor"));
		ObjC.SendVoid(descriptor, SelSetCounterSet, counterSet);
		ObjC.SendVoid(descriptor, SelSetSampleCount, (nuint)sampleCount);
		ObjC.SendVoid(descriptor, SelSetStorageMode, (nuint)Mtl.StorageMode.Shared);
		ObjC.SetLabel(descriptor, label);
		nint nsError = 0;
		var buffer = ((delegate* unmanaged<nint, nint, nint, nint*, nint>)ObjC.MsgSend)(Handle, SelNewCounterSampleBuffer, descriptor, &nsError);
		ObjC.Release(descriptor);
		error = buffer == 0 ? ObjC.Describe(nsError) : null;
		return new MtlCounterSampleBuffer(buffer);
	}

	/// <summary>
	/// The CPU's clock, in nanoseconds, and the GPU's, in its own ticks, read together: two readings apart give the ratio
	/// that turns GPU ticks into time. A reading can trap into the kernel, so it is taken sparingly.
	/// </summary>
	public void SampleTimestamps(out ulong cpuNanoseconds, out ulong gpuTicks)
	{
		ulong cpu, gpu;
		((delegate* unmanaged<nint, nint, ulong*, ulong*, void>)ObjC.MsgSend)(Handle, SelSampleTimestamps, &cpu, &gpu);
		cpuNanoseconds = cpu;
		gpuTicks = gpu;
	}

	/// <summary>Compile Metal Shading Language source into a library, or throw with the compiler's message.</summary>
	public nint NewLibrary(string source, string label)
	{
		var text = ObjC.NewString(source);
		nint error = 0;
		var library = ((delegate* unmanaged<nint, nint, nint, nint, nint*, nint>)ObjC.MsgSend)(Handle, SelNewLibraryWithSource, text, 0, &error);
		ObjC.Release(text);
		return library != 0 ? library : throw new MetalException($"Metal could not compile shader '{label}': {ObjC.Describe(error)}");
	}

	/// <summary>An entry point of a compiled library, or throw when it has none of that name.</summary>
	public static nint NewFunction(nint library, string name, string label)
	{
		var text = ObjC.NewString(name);
		var function = ObjC.Send(library, SelNewFunctionWithName, text);
		ObjC.Release(text);
		return function != 0 ? function : throw new MetalException($"Shader '{label}' has no entry point '{name}'.");
	}

	public nint NewRenderPipelineState(MtlPipelineDescriptor descriptor, string label)
	{
		nint error = 0;
		var state = ((delegate* unmanaged<nint, nint, nint, nint*, nint>)ObjC.MsgSend)(Handle, SelNewRenderPipelineState, descriptor.Handle, &error);
		return state != 0 ? state : throw new MetalException($"Metal could not make a pipeline for technique '{label}': {ObjC.Describe(error)}");
	}

	public nint NewComputePipelineState(nint function, string label)
	{
		nint error = 0;
		var state = ((delegate* unmanaged<nint, nint, nint, nint*, nint>)ObjC.MsgSend)(Handle, SelNewComputePipelineState, function, &error);
		return state != 0 ? state : throw new MetalException($"Metal could not make a compute pipeline for technique '{label}': {ObjC.Describe(error)}");
	}

	public MtlTexture NewTexture(MtlTextureDescriptor descriptor)
	{
		var texture = ObjC.Send(Handle, SelNewTexture, descriptor.Handle);
		return texture != 0 ? new MtlTexture(texture) : throw new MetalException("Metal could not make a texture (out of memory, or a size or format the device does not take).");
	}

	public nint NewSamplerState(MtlSamplerDescriptor descriptor)
	{
		var sampler = ObjC.Send(Handle, SelNewSamplerState, descriptor.Handle);
		return sampler != 0 ? sampler : throw new MetalException("Metal could not make a sampler (a mode the device does not take).");
	}

	public nint NewDepthStencilState(MtlDepthStencilDescriptor descriptor)
	{
		var state = ObjC.Send(Handle, SelNewDepthStencilState, descriptor.Handle);
		return state != 0 ? state : throw new MetalException("Metal could not make a depth-stencil state.");
	}

	public MtlBuffer NewBuffer(int length, Mtl.ResourceOptions options)
	{
		var buffer = ((delegate* unmanaged<nint, nint, nuint, ulong, nint>)ObjC.MsgSend)(Handle, SelNewBufferWithLength, (nuint)Math.Max(length, 16), (ulong)options);
		return buffer != 0 ? new MtlBuffer(buffer) : throw new MetalException($"Metal could not make a buffer of {length} bytes.");
	}

	public MtlBuffer NewBuffer(ReadOnlySpan<byte> bytes, Mtl.ResourceOptions options)
	{
		if (bytes.IsEmpty)
			return NewBuffer(16, options);
		fixed (byte* p = bytes)
		{
			var buffer = ((delegate* unmanaged<nint, nint, byte*, nuint, ulong, nint>)ObjC.MsgSend)(Handle, SelNewBufferWithBytes, p, (nuint)bytes.Length, (ulong)options);
			return buffer != 0 ? new MtlBuffer(buffer) : throw new MetalException($"Metal could not make a buffer of {bytes.Length} bytes.");
		}
	}
}
