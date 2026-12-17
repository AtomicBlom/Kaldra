using System.Text.Json;
using System.Text.RegularExpressions;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// A named technique as Metal holds it, made once at <c>DefineTechnique</c>: its compiled library and entry-point
/// functions, its <see cref="MetalBindingModel"/>, its vertex streams and the fixed-function intent its pipelines bake
/// in. The render pipeline depends on the pass's attachment formats, so the render context bakes and caches one per
/// format set (<see cref="BakeRender"/>), as the other backends do; a compute technique has one pipeline, made here.
/// </summary>
/// <remarks>
/// Vertex buffers share the vertex stage's buffer table with the shader's own buffers, so they take the top of it:
/// the technique's first stream at <see cref="TopBufferIndex"/>, its second just below. The shader's own buffers are
/// numbered up from 0, and a technique whose two would meet is refused.
/// </remarks>
internal sealed partial class MetalTechniqueTemplate : IDisposable
{
	/// <summary>The highest buffer index Metal gives a vertex function.</summary>
	public const int TopBufferIndex = 30;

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

	/// <summary>The compute pipeline of a compute technique, or zero.</summary>
	public nint ComputePipeline { get; private init; }

	/// <summary>The threads in one of the kernel's threadgroups, as it declares them (<c>[numthreads]</c>).</summary>
	public Mtl.Size ThreadsPerGroup { get; private init; }

	/// <summary>The per-vertex stream: the technique's layout, or <see cref="VertexLayout.MeshStandard"/> for a mesh
	/// technique that names none, or null for one that fabricates its vertices.</summary>
	public VertexLayout? Layout { get; private init; }

	/// <summary>The per-instance stream, or null.</summary>
	public VertexLayout? Instance { get; private init; }

	/// <summary>The buffer index the per-vertex stream binds at, or -1.</summary>
	public int VertexBufferIndex { get; private init; } = -1;

	/// <summary>The buffer index the per-instance stream binds at, or -1.</summary>
	public int InstanceBufferIndex { get; private init; } = -1;

	/// <summary>The <c>[[attribute(n)]]</c> each stream attribute feeds, per-vertex then per-instance, in the order the
	/// shader declares its vertex input.</summary>
	public int[] AttributeIndices { get; private init; } = [];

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
		if (descriptor.IsCompute)
		{
			var kernel = MtlDevice.NewFunction(library, Pick(entries, "kernel", descriptor.FragmentEntry, descriptor.Shader), descriptor.Shader);
			return new MetalTechniqueTemplate(device)
			{
				Shader = descriptor.Shader,
				Bindings = bindings,
				Reflected = reflected,
				Descriptor = descriptor,
				Library = library,
				VertexFunction = 0,
				FragmentFunction = kernel,
				ComputePipeline = device.NewComputePipelineState(kernel, descriptor.Shader),
				ThreadsPerGroup = ThreadGroupSize(reflectionJson, descriptor.Shader),
			};
		}

		var vertexEntry = Pick(entries, "vertex", descriptor.VertexEntry, descriptor.Shader);
		var vertex = MtlDevice.NewFunction(library, vertexEntry, descriptor.Shader);
		var fragment = MtlDevice.NewFunction(library, Pick(entries, "fragment", descriptor.FragmentEntry, descriptor.Shader), descriptor.Shader);

		var layout = descriptor.Layout ?? (descriptor.HasVertexInput ? VertexLayout.MeshStandard : null);
		var instance = descriptor.Instance;
		var streams = (layout is null ? 0 : 1) + (instance is null ? 0 : 1);
		if (streams > 0 && bindings.BufferSlotsUsed > TopBufferIndex + 1 - streams)
			throw new MetalException($"Shader '{descriptor.Shader}' binds buffers up to index {bindings.BufferSlotsUsed - 1}, which meets the vertex streams at the top of Metal's buffer table.");

		return new MetalTechniqueTemplate(device)
		{
			Shader = descriptor.Shader,
			Bindings = bindings,
			Reflected = reflected,
			Descriptor = descriptor,
			Library = library,
			VertexFunction = vertex,
			FragmentFunction = fragment,
			Layout = layout,
			Instance = instance,
			VertexBufferIndex = layout is null ? -1 : TopBufferIndex,
			InstanceBufferIndex = instance is null ? -1 : layout is null ? TopBufferIndex : TopBufferIndex - 1,
			AttributeIndices = StageInAttributes(source, vertexEntry),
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

		var descriptor = MtlPipelineDescriptor.Create();
		var vertexDescriptor = default(MtlVertexDescriptor);
		try
		{
			descriptor.SetVertexFunction(VertexFunction);
			descriptor.SetFragmentFunction(FragmentFunction);
			if (Layout is not null || Instance is not null)
			{
				vertexDescriptor = MakeVertexDescriptor();
				descriptor.SetVertexDescriptor(vertexDescriptor.Handle);
			}
			var (blend, source, destination) = MetalFormatMapping.ToMetal(Descriptor.Blend);
			for (var i = 0; i < colorFormats.Length; i++)
				descriptor.SetColor(i, colorFormats[i], blend, source, destination);
			if (depthFormat != Mtl.PixelFormat.Invalid)
				descriptor.SetDepthFormat(depthFormat);
			descriptor.SetSampleCount(samples);
			descriptor.SetAlphaToCoverage(Descriptor.AlphaToCoverage && samples > 1);
			return _device.NewRenderPipelineState(descriptor, technique);
		}
		finally
		{
			descriptor.Release();
			if (vertexDescriptor.Handle != 0)
				vertexDescriptor.Release();
		}
	}

	// Each stream attribute at the [[attribute(n)]] the shader gave it: the parsed order when it accounts for every
	// attribute of the streams, else one after another (a shader that reads only the first few of a layout's attributes
	// declares just those, at 0, 1, …).
	private MtlVertexDescriptor MakeVertexDescriptor()
	{
		var vertexDescriptor = MtlVertexDescriptor.Create();
		var total = (Layout?.Attributes.Length ?? 0) + (Instance?.Attributes.Length ?? 0);
		var parsed = AttributeIndices.Length == total;
		var attribute = 0;
		foreach (var (stream, bufferIndex) in (ReadOnlySpan<(VertexLayout?, int)>)[(Layout, VertexBufferIndex), (Instance, InstanceBufferIndex)])
		{
			if (stream is null)
				continue;
			var step = stream.InputRate == VertexInputRate.PerInstance ? Mtl.VertexStepFunction.PerInstance : Mtl.VertexStepFunction.PerVertex;
			vertexDescriptor.SetLayout(bufferIndex, stream.Stride, step);
			for (var i = 0; i < stream.Attributes.Length; i++)
			{
				var index = parsed ? AttributeIndices[attribute] : attribute;
				attribute++;
				vertexDescriptor.SetAttribute(index, MetalFormatMapping.ToMetal(stream.Attributes[i].Format), stream.Offsets[i], bufferIndex);
			}
		}
		return vertexDescriptor;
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

	// The [[attribute(n)]] of each field of the vertex entry's [[stage_in]] struct, in declaration order; empty when it
	// reads no vertex buffer.
	private static int[] StageInAttributes(string source, string vertexEntry)
	{
		var declaration = Regex.Match(source, @"\[\[vertex\]\]\s+[\w:<>]+\s+" + Regex.Escape(vertexEntry) + @"\s*\(");
		if (!declaration.Success)
			return [];
		var body = source.IndexOf('{', declaration.Index);
		var parameters = source[declaration.Index..(body < 0 ? source.Length : body)];
		var stageIn = StageInParameter().Match(parameters);
		if (!stageIn.Success)
			return [];
		var type = stageIn.Groups["type"].Value;
		foreach (Match s in StructDeclaration().Matches(source))
		{
			if (s.Groups["name"].Value != type)
				continue;
			List<int> indices = [];
			foreach (Match a in AttributeIndex().Matches(s.Groups["body"].Value))
				indices.Add(int.Parse(a.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture));
			return [.. indices];
		}
		return [];
	}

	// The kernel's threadgroup size, which Metal takes at the dispatch rather than from the function.
	private static Mtl.Size ThreadGroupSize(byte[]? reflectionJson, string shader)
	{
		if (reflectionJson is not null)
		{
			using var doc = JsonDocument.Parse(reflectionJson);
			if (doc.RootElement.TryGetProperty("entryPoints", out var entryPoints) && entryPoints.ValueKind == JsonValueKind.Array)
			{
				foreach (var entry in entryPoints.EnumerateArray())
				{
					if (!entry.TryGetProperty("threadGroupSize", out var size) || size.ValueKind != JsonValueKind.Array || size.GetArrayLength() != 3)
						continue;
					return new Mtl.Size((nuint)size[0].GetInt32(), (nuint)size[1].GetInt32(), (nuint)size[2].GetInt32());
				}
			}
		}
		throw new MetalException($"Compute shader '{shader}' gives no threadgroup size in its reflection.");
	}

	[GeneratedRegex(@"\[\[(?<stage>vertex|fragment|kernel)\]\]\s+[\w:<>]+\s+(?<name>\w+)\s*\(")]
	private static partial Regex EntryPoint();

	[GeneratedRegex(@"(?<type>\w+)\s+\w+\s*\[\[stage_in\]\]")]
	private static partial Regex StageInParameter();

	[GeneratedRegex(@"struct\s+(?<name>\w+)\s*\{(?<body>[^}]*)\}")]
	private static partial Regex StructDeclaration();

	[GeneratedRegex(@"\[\[attribute\((?<n>\d+)\)\]\]")]
	private static partial Regex AttributeIndex();

	public void Dispose()
	{
		ObjC.Release(_writeDepth);
		ObjC.Release(_readDepth);
		ObjC.Release(ComputePipeline);
		ObjC.Release(VertexFunction);
		ObjC.Release(FragmentFunction);
		ObjC.Release(Library);
	}
}
