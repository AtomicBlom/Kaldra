using System.Text.RegularExpressions;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// A named technique as Metal holds it, made once at <c>DefineTechnique</c>: its compiled library and entry-point
/// functions, its <see cref="MetalBindingModel"/>, and the fixed-function intent its pipelines bake in. The render
/// pipeline itself depends on the pass's attachment formats, so the render context bakes and caches one per format set
/// (<see cref="BakeRender"/>), as the other backends do.
/// </summary>
internal sealed partial class MetalTechniqueTemplate : IDisposable
{
	private readonly MtlDevice _device;
	private nint _writeDepth;
	private nint _readDepth;

	private MetalTechniqueTemplate(MtlDevice device) => _device = device;

	public required string Shader { get; init; }
	public required MetalBindingModel Bindings { get; init; }
	public required ShaderBindingMap Reflected { get; init; }
	public required TechniqueDescriptor Descriptor { get; init; }
	public required nint Library { get; init; }

	/// <summary>The vertex function, or zero for a compute technique.</summary>
	public required nint VertexFunction { get; init; }

	/// <summary>The fragment function, or the kernel for a compute technique.</summary>
	public required nint FragmentFunction { get; init; }

	/// <summary>The sampled inputs the technique reads: what a pass supplies to <c>FullScreen</c> or <c>Draw</c>.</summary>
	public int SampleCount => Bindings.SampledTextures.Length;

	public static MetalTechniqueTemplate Create(MtlDevice device, string source, byte[]? reflectionJson, TechniqueDescriptor descriptor)
	{
		var bindings = MetalBindingModel.Parse(reflectionJson, source);
		var reflected = ShaderBindingMap.From(bindings.Reflection, bindings.ComparedBindings);
		ShaderBindingMap.CheckCompare(descriptor.Shader, reflected.ComparedCount, descriptor.SampleCompare);
		reflected.CheckDrawStorage(descriptor.Shader, descriptor.IsCompute);

		var library = device.NewLibrary(source, descriptor.Shader);
		ObjC.SetLabel(library, descriptor.Shader);
		var entries = EntryPoints(source);
		nint vertex = 0, fragment;
		if (descriptor.IsCompute)
		{
			fragment = MtlDevice.NewFunction(library, Pick(entries, "kernel", descriptor.FragmentEntry, descriptor.Shader), descriptor.Shader);
		}
		else
		{
			vertex = MtlDevice.NewFunction(library, Pick(entries, "vertex", descriptor.VertexEntry, descriptor.Shader), descriptor.Shader);
			fragment = MtlDevice.NewFunction(library, Pick(entries, "fragment", descriptor.FragmentEntry, descriptor.Shader), descriptor.Shader);
		}

		return new MetalTechniqueTemplate(device)
		{
			Shader = descriptor.Shader,
			Bindings = bindings,
			Reflected = reflected,
			Descriptor = descriptor,
			Library = library,
			VertexFunction = vertex,
			FragmentFunction = fragment,
		};
	}

	/// <summary>
	/// Make the render pipeline for one set of attachment formats. Owned by the caller, who caches it per format set and
	/// releases it with the template.
	/// </summary>
	public nint BakeRender(string technique, ReadOnlySpan<Mtl.PixelFormat> colorFormats, Mtl.PixelFormat depthFormat, int samples)
	{
		if (Descriptor.IsCompute)
			throw new MetalException($"Technique '{technique}' is a compute technique; it is dispatched, not drawn.");
		if (Descriptor.HasVertexInput)
			throw new MetalException($"Technique '{technique}' reads vertex buffers, and the Metal backend does not draw meshes.");

		var descriptor = MtlPipelineDescriptor.Create();
		try
		{
			descriptor.SetVertexFunction(VertexFunction);
			descriptor.SetFragmentFunction(FragmentFunction);
			var (blend, source, destination) = MetalFormatMapping.ToMetal(Descriptor.Blend);
			for (var i = 0; i < colorFormats.Length; i++)
				descriptor.SetColor(i, colorFormats[i], blend, source, destination);
			if (depthFormat != Mtl.PixelFormat.Invalid)
				descriptor.SetDepthFormat(depthFormat);
			descriptor.SetSampleCount(samples);
			descriptor.SetAlphaToCoverage(Descriptor.AlphaToCoverage && samples > 1);
			var pipeline = _device.NewRenderPipelineState(descriptor, technique);
			return pipeline;
		}
		finally
		{
			descriptor.Release();
		}
	}

	/// <summary>The technique's depth test, writing depth or not (a pass that reads its depth target only does not).</summary>
	public nint DepthState(bool write)
	{
		ref var state = ref write ? ref _writeDepth : ref _readDepth;
		if (state != 0)
			return state;
		var descriptor = MtlDepthStencilDescriptor.Create(MetalFormatMapping.ToMetal(Descriptor.DepthTest), write);
		state = _device.NewDepthStencilState(descriptor);
		descriptor.Release();
		return state;
	}

	// Each [[vertex]], [[fragment]] and [[kernel]] function the source declares, by stage. The emitted names, not the
	// source's: Slang renames an entry point whose name Metal reserves.
	private static List<(string Stage, string Name)> EntryPoints(string source)
	{
		List<(string, string)> entries = [];
		foreach (Match m in EntryPoint().Matches(source))
			entries.Add((m.Groups["stage"].Value, m.Groups["name"].Value));
		return entries;
	}

	// The stage's entry the descriptor names, or one Slang renamed from it, or the stage's only one.
	private static string Pick(List<(string Stage, string Name)> entries, string stage, string wanted, string shader)
	{
		var ofStage = entries.Where(e => e.Stage == stage).Select(e => e.Name).ToList();
		var match = ofStage.FirstOrDefault(n => n == wanted) ?? ofStage.FirstOrDefault(n => n.StartsWith(wanted + "_", StringComparison.Ordinal));
		if (match is not null)
			return match;
		return ofStage.Count == 1
			? ofStage[0]
			: throw new MetalException($"Shader '{shader}' has {ofStage.Count} {stage} entry points ({string.Join(", ", ofStage)}) and none is '{wanted}'.");
	}

	[GeneratedRegex(@"\[\[(?<stage>vertex|fragment|kernel)\]\]\s+[\w:<>]+\s+(?<name>\w+)\s*\(")]
	private static partial Regex EntryPoint();

	public void Dispose()
	{
		ObjC.Release(_writeDepth);
		ObjC.Release(_readDepth);
		ObjC.Release(VertexFunction);
		ObjC.Release(FragmentFunction);
		ObjC.Release(Library);
	}
}
