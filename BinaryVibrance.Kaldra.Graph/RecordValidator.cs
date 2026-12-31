using System.Collections.Immutable;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Checks each recorded draw against what its pass declared. Deriving the graph already rejects a declaration that
/// contradicts itself; this catches the <em>recording</em> contradicting the declaration — binding a resource the pass
/// never asked for, handing a mesh to a technique that fabricates its own vertices, pushing bytes no channel of the
/// technique can carry.
/// <para>
/// It is one implementation rather than three because it speaks only in neutral terms — a <see cref="GraphPass"/>, a
/// technique name, resource handles and byte counts — and never touches a backend type. That is also what makes the
/// bulk of it testable without a device.
/// </para>
/// <para>
/// <strong>Hot path.</strong> This runs per draw. Every scan is a manual <c>for</c> over
/// <see cref="GraphPass.Accesses"/>: no LINQ, no lambdas, and in particular never
/// <see cref="GraphPass.ResourcesWith"/>, which is an iterator method and allocates (its allocation-free counterpart
/// is <see cref="GraphPass.ResourceIdsWith"/>, which collects ids rather than searching for one). The steady render
/// loop must not allocate managed memory.
/// </para>
/// <para>
/// <strong>This is where a backend's record-path policy belongs.</strong> The verb implementations themselves
/// (<c>*RenderContext.Verbs.cs</c>) are deliberately left per backend and unshared: they are nearly all
/// descriptor-set, root-signature and bind-group construction, and the only neutral part is a small geometry-source
/// switch — an abstraction over that would carry more indirection than it removes. So when the three verb paths differ
/// on a <em>rule</em> rather than on an API call, the rule moves here instead of the code moving anywhere.
/// </para>
/// </summary>
public sealed class RecordValidator(bool enabled, TechniqueRegistry techniques, DrawListStreams streams, LiveTextures textures)
{
	private GraphPass? _pass;

	/// <summary>
	/// Whether the per-draw declaration scans run. The checks that replace an existing throw — a null mesh, a push
	/// with nowhere to go — run either way, because gating those would <em>remove</em> a diagnostic in a release build
	/// rather than merely skip a new one.
	/// </summary>
	public bool Enabled { get; } = enabled;

	/// <summary>
	/// Whether the device filters 32-bit float textures linearly (<see cref="EngineCapabilities.Float32Filterable"/>), set
	/// by the engine from its capabilities. Where it is false, a technique with <c>LinearFilter</c> that samples a 32-bit
	/// float target (<c>Format.IsFloat32</c>, <see cref="FormatExtensions"/>) throws: WebGPU rejects the binding, and a
	/// Vulkan device without the filter samples undefined values without a word, so the check runs with validation off too.
	/// </summary>
	public bool Float32Filterable { get; set; } = true;

	/// <summary>
	/// The bound used for a push into a constant buffer whose declared size reflection did not report — the portable
	/// device floor for a uniform buffer binding (Vulkan guarantees at least this much; DirectX 12 and WebGPU allow
	/// four times it). Deliberately a backstop against a runaway push, not a claim about the device: a real limit
	/// would be queried from the adapter.
	/// </summary>
	public const int UnknownUniformSlotBytes = 16 * 1024;

	/// <summary>The pass currently recording, for the messages. Null before the first pass of the frame.</summary>
	public GraphPass? Pass => _pass;

	private string PassName => _pass?.Name ?? "<none>";

	/// <summary>
	/// Note which pass is recording. Called from each backend's <c>BeginPass</c>; the validator holds the reference
	/// rather than a flattened copy, which costs nothing and keeps every access kind available.
	/// </summary>
	public void BeginPass(GraphPass pass) => _pass = pass;

	/// <summary>
	/// Validate a fullscreen pass's inputs: one texture for each sampler its shader declares, of the shape it declares, with
	/// the graph's own among them declared by the pass's <c>.Samples</c>.
	/// </summary>
	public void FullScreen(string technique, SampledTextures inputs) => RequireSampled(technique, inputs);

	/// <summary>Validate a compute dispatch's sampled textures, as a fullscreen pass's, and its read-write storage against the pass's declarations.</summary>
	public void Dispatch(string technique, SampledTextures sampled, ReadOnlySpan<ResourceHandle> storage)
	{
		RequireSampled(technique, sampled);
		RequireDeclared(technique, storage, AccessKind.ReadWrite, ".ReadWrites");
	}

	/// <summary>Validate a draw: its sampled inputs, its geometry source, and that it agrees with the technique's shape.</summary>
	public void Draw(in DrawCall call)
	{
		// A draw with a material samples the material's textures, which are held to the shader where materials are
		if (call.Material is null)
			RequireSampled(call.Technique, call.Sampled);
		else if (!call.Sampled.IsEmpty)
			throw new InvalidDrawCallException(
				PassName,
				call.Technique,
				$"the draw on technique '{call.Technique}' has a Material and names {call.Sampled.Length} texture(s) in Sampled too, " +
				"and a draw takes its textures from one or the other. Name them all in Sampled, the material's among them, and " +
				"put its parameters in Uniforms.");
		if (!Enabled)
			return;

		if (call.SkinnedVertices is { } skinned)
			RequireDeclared(call.Technique, skinned, AccessKind.ReadVertex, ".ReadsVertex");
		if (call.Instances.GpuBuffer is { } instances)
			RequireDeclared(call.Technique, instances, AccessKind.ReadVertex, ".ReadsVertex");
		if (call.Instances.IndirectBuffer is { } arguments)
			RequireDeclared(call.Technique, arguments, AccessKind.ReadIndirect, ".ReadsIndirect");

		var record = techniques.Find(call.Technique);
		if (record is null)
			return; // an unregistered name is reported by the backend's own lookup, with a better message than this

		if (call.Mesh is not null && !record.TakesVertices)
		{
			throw new TechniqueMismatchException(
				$"Pass '{PassName}': the draw supplies a Mesh but technique '{call.Technique}' was defined without " +
				"HasVertexInput or a Layout, so it fabricates its own vertices from the vertex index and the mesh " +
				"would be ignored. Declare the layout, or drop the mesh and set VertexCount.",
				call.Technique);
		}

		if (call.SkinnedVertices is { Stride: > 0 } written && record.TakesVertices && written.Stride != record.VertexStride)
		{
			throw new TechniqueMismatchException(
				$"Pass '{PassName}': technique '{call.Technique}' reads {record.VertexStride} bytes to a vertex, but '{written.Name}', the " +
				$"draw's SkinnedVertices, was declared with {written.Stride}-byte elements, so every vertex past the first would be read " +
				"from the wrong place. Declare the buffer with the technique's Layout, or give the technique the layout the " +
				"compute pass writes.",
				call.Technique);
		}

		if (call.Mesh is null && call.VertexCount <= 0 && call.Instances.IsEmpty)
		{
			throw new InvalidDrawCallException(
				PassName,
				call.Technique,
				$"the draw on technique '{call.Technique}' has no Mesh, so it is a procedural draw and needs " +
				$"VertexCount > 0 or an instance source; got VertexCount={call.VertexCount} and no instances.");
		}
	}

	/// <summary>
	/// The mesh a draw must have to reach a mesh-binding path. Always checked, even with validation off: the
	/// alternative is a bare "Nullable object must have a value" that names neither the pass nor the technique.
	/// </summary>
	public Mesh RequireMesh(in DrawCall call) =>
		call.Mesh ?? throw new InvalidDrawCallException(
			PassName,
			call.Technique,
			$"the draw on technique '{call.Technique}' binds mesh geometry but its Mesh is null. Set Mesh, or use a " +
			"procedural draw (VertexCount plus an instance source).");

	/// <summary>
	/// Validate a draw list's identity and its textures. All of it is <strong>always checked</strong>, validation on or
	/// off, because every mistake it catches is silent: nothing else reports it, and the frame draws something wrong.
	/// <para>
	/// A stable identity must name a stream <see cref="IEngine.AllocateDrawListStream"/> minted. A backend keeps a stable
	/// stream's geometry and skips the upload while the revision holds, so two producers sharing a number at matching
	/// revisions would draw each other's geometry. It is one comparison.
	/// </para>
	/// <para>
	/// A graph texture must sample as a filterable float: a draw-list technique reads one <c>Texture2D</c> through a
	/// filtering sampler, and binding a depth or integer image there is a device error on one backend and garbage on
	/// another. And it must be declared with <c>.Samples</c> on the recording pass, like every other sampled input, because
	/// that edge is what orders the list after the texture's producer and moves the image into a sampleable layout. A
	/// <see cref="TextureRef"/> sits in a producer's array, where it outlives the graph it came from, so an undeclared or
	/// stale one is likelier here than in a pass's own bindings; and the backend resolves it by id, so a stale one would
	/// bind whatever the new graph has under that id. The check is a scan of the pass's declarations per graph texture,
	/// and engine textures need none of it: they are not graph resources and are always sampleable.
	/// </para>
	/// <para>
	/// An engine texture must be flat, and so must the technique's sampler: a list's vertices carry two texture coordinates,
	/// and nothing in a list says which layer of an array or which slice of a volume it would mean.
	/// </para>
	/// </summary>
	public void DrawList(string technique, in DrawListIdentity identity, ReadOnlySpan<TextureRef> textures)
	{
		var samplers = techniques.Find(technique)?.Shape.Samplers ?? default;
		if (!samplers.IsDefaultOrEmpty && samplers[0].Shape is { } shape && shape != TextureShape.Flat)
		{
			throw new TechniqueMismatchException(
				$"Pass '{PassName}': a draw list on technique '{technique}', whose shader declares '{samplers[0].Name}' as " +
				$"Sampler{samplers[0].Dimension}. A draw list samples flat textures only: declare it Sampler2D, or draw instances of a quad.",
				technique);
		}

		if (identity.IsStable && !streams.IsMinted(identity.Stream))
		{
			throw new InvalidDrawCallException(
				PassName,
				technique,
				$"a draw list on technique '{technique}' names stable stream {identity.Stream}, which this engine's " +
				"AllocateDrawListStream did not mint. Allocate a stream per stable list from IEngine.AllocateDrawListStream, " +
				"or pass DrawListIdentity.Transient for a list that is rebuilt every frame.");
		}

		for (var i = 0; i < textures.Length; i++)
		{
			if (textures[i].Resource is not { } resource)
			{
				var texture = textures[i].Texture;
				if (texture.Shape != TextureShape.Flat)
				{
					throw new InvalidDrawCallException(
						PassName,
						technique,
						$"a draw list on technique '{technique}' names texture {texture.Id}, which is {SampledShapes.Describe(texture)}, " +
						"and a draw list samples flat textures only. Draw instances of a quad instead, each with its layer.");
				}
				continue;
			}
			if (!resource.Format.IsFilterableFloat)
			{
				throw new InvalidDrawCallException(
					PassName,
					technique,
					$"a draw list on technique '{technique}' samples graph texture '{resource.Name}' ({resource.Format}), " +
					"but a draw list reads its textures as filterable floats, which a depth, integer or 32-bit float target " +
					"cannot be on every backend. Copy it into a colour target the list can sample.");
			}
			RequireDeclared(technique, resource, AccessKind.Sample, ".Samples", sameName: true, always: true);
		}
	}

	// Everything the textures of a draw or dispatch are held to. All of it but the declaration check runs with validation off
	// too: a sampler left unfilled, or filled with something it can't read, samples undefined texels without a word. It is
	// one comparison of two counts, then a few for each texture.
	private void RequireSampled(string technique, SampledTextures sampled)
	{
		var record = techniques.Find(technique);
		var samplers = record?.Shape.Samplers ?? default;
		if (!samplers.IsDefault && sampled.Length != samplers.Length)
			throw WrongCount(technique, samplers, sampled.Length);
		for (var i = 0; i < sampled.Length; i++)
		{
			var texture = sampled[i];
			if (texture.Resource is { } target)
			{
				RequireFilterable(technique, record, target);
				RequireShape(technique, samplers, i, target);
				RequireDeclared(technique, target, AccessKind.Sample, ".Samples");
			}
			else
			{
				RequireUploaded(technique, record, i, texture.Texture);
			}
		}
	}

	private TechniqueMismatchException WrongCount(string technique, ImmutableArray<ShaderBinding> samplers, int given)
	{
		var problem = given < samplers.Length
			? $"which leaves {SamplerName(samplers, given)} with none"
			: "which is more than it reads";
		var hint = given == 0 ? " A mesh draw may take them from a Material instead." : "";
		return new TechniqueMismatchException(
			$"Pass '{PassName}': the shader of technique '{technique}' declares {samplers.Length} sampler(s) and is given {given} " +
			$"texture(s), {problem}. Name one for each sampler, in the order the shader declares them: a target the pass " +
			$".Samples, or a texture the app uploaded.{hint}",
			technique);
	}

	// A texture the app uploaded has to be one this engine still has, of the shape its sampler was declared for. It is a
	// colour format, whatever its shape, so it can't be for a sampler that compares depth.
	private void RequireUploaded(string technique, TechniqueRecord? record, int slot, Texture texture)
	{
		var samplers = record?.Shape.Samplers ?? default;
		if (!textures.Contains(texture))
		{
			throw new InvalidDrawCallException(PassName, technique, texture.Id == 0
				? $"technique '{technique}' is given nothing for {SamplerName(samplers, slot)}: what is named there is an " +
					"unassigned handle, a null target or a default Texture. Keep the target the graph's build made, or upload a " +
					"texture with IEngine.CreateTexture, before the pass runs."
				: $"technique '{technique}' is given texture {texture.Id} for {SamplerName(samplers, slot)}, which this engine does " +
					"not have: either IEngine.ReleaseTexture released it, or another engine made it.");
		}
		if (samplers.IsDefaultOrEmpty)
			return;
		if (record!.Shape.IsCompared(slot))
		{
			throw new TechniqueMismatchException(
				$"Pass '{PassName}': the shader of technique '{technique}' reads {SamplerName(samplers, slot)}, by comparison, and is " +
				$"given texture {texture.Id}, which the app uploaded. An uploaded texture is a colour format, and only depth can be " +
				"compared: give it a depth target the pass .Samples.",
				technique);
		}
		if (samplers[slot].Shape is not { } declared || declared == texture.Shape)
			return;
		throw new TechniqueMismatchException(
			$"Pass '{PassName}': the shader of technique '{technique}' declares '{samplers[slot].Name}' as Sampler{samplers[slot].Dimension}, " +
			$"and texture {texture.Id}, which it is given for its sampler {slot}, is {SampledShapes.Describe(texture)}. {SampledShapes.Remedy(texture.Shape)}",
			technique);
	}

	private static string SamplerName(ImmutableArray<ShaderBinding> samplers, int slot) =>
		samplers.IsDefaultOrEmpty ? $"its sampler {slot}" : $"'{samplers[slot].Name}', its sampler {slot}";

	// A linear technique can't sample a 32-bit float on a device that doesn't filter one (Float32Filterable). Free where the
	// device does, which is every desktop GPU. An uploaded texture is never 32-bit float.
	private void RequireFilterable(string technique, TechniqueRecord? record, ResourceHandle target)
	{
		if (Float32Filterable || !target.Format.IsFloat32 || record is not { Descriptor.LinearFilter: true })
			return;
		throw new PassBindingException(
			PassName,
			target.Name,
			$"technique '{technique}' samples '{target.Name}' ({target.Format}) with a linear filter, and this device " +
			"cannot filter a 32-bit float texture (EngineCapabilities.Float32Filterable is false; WebGPU needs " +
			"float32-filterable). Sample it with a technique without LinearFilter, which reads the same texels.");
	}

	// A graph's target is flat, or a cube's six faces, and the shader has to declare the sampler for which
	private void RequireShape(string technique, ImmutableArray<ShaderBinding> samplers, int slot, ResourceHandle target)
	{
		if (samplers.IsDefaultOrEmpty)
			return;
		var shape = target.IsCube ? TextureShape.Cube : TextureShape.Flat;
		if (samplers[slot].Shape is not { } declared || declared == shape)
			return;
		throw new PassBindingException(
			PassName,
			target.Name,
			$"technique '{technique}' declares '{samplers[slot].Name}' as Sampler{samplers[slot].Dimension}, and '{target.Name}', its sampled " +
			$"input {slot}, is a {(shape == TextureShape.Cube ? "cube" : "flat")} target. {SampledShapes.Remedy(shape)}");
	}

	/// <summary>
	/// Validate that a push has somewhere to go and fits it. <strong>Always checked</strong>, because the alternative
	/// is what this replaces: the bytes silently truncated, or dropped entirely.
	/// <para>
	/// A push is delivered by exactly one channel. <em>Uniform</em>: when the technique reflects a constants buffer
	/// the pass's <c>.Reads</c> have not filled, the bytes are staged into that slot and must fit <em>its declared
	/// size</em> — it is a real buffer, but a buffer of the size the shader declared. <em>Scalar</em>: otherwise they
	/// go to the technique's inline push/root-constant block and must fit that. Neither available is an error.
	/// </para>
	/// <para>
	/// This is an overflow bound, not a layout check. A constant buffer's reflected size includes padding to its
	/// 16-byte rows, so a push that fits is not thereby laid out the way the shader reads it.
	/// </para>
	/// </summary>
	/// <param name="technique">The technique being recorded, for the message.</param>
	/// <param name="pushBytes">Size of the pushed span in bytes (<c>push.Length * sizeof(float)</c>).</param>
	/// <param name="routesToUniform">Whether the backend resolved this push to a free constant-buffer slot.</param>
	/// <param name="uniformSlot">Which slot it routes to; only read when <paramref name="routesToUniform"/>.</param>
	/// <param name="scalarPushBytes">Capacity of the technique's inline scalar block, or 0 when it declares none. Only read when the push does not route to a uniform slot.</param>
	public void PushFits(string technique, int pushBytes, bool routesToUniform, int uniformSlot, int scalarPushBytes)
	{
		if (pushBytes == 0)
			return;

		if (routesToUniform)
		{
			// A reflected 0 means the slot's size is unknown, not that it holds nothing — a shader with no sidecar
			// reports nothing at all. Falling back to the portable floor keeps the pathological case bounded without
			// rejecting a push the shader would have accepted.
			var declared = techniques.Find(technique)?.Shape.UniformSlotBytes(uniformSlot) ?? 0;
			var bound = declared > 0 ? declared : UnknownUniformSlotBytes;
			if (pushBytes > bound)
			{
				throw new TechniqueMismatchException(
					$"Pass '{PassName}': pushed {Floats(pushBytes)} to technique '{technique}', but the constant buffer " +
					$"at uniform slot {uniformSlot} holds {bound} bytes" +
					(declared > 0 ? "" : " (no reflected size; this is the portable fallback bound)") +
					". Shrink the push, or widen the block in the shader.",
					technique);
			}
			return;
		}

		if (scalarPushBytes == 0)
		{
			throw new TechniqueMismatchException(
				$"Pass '{PassName}': pushed {Floats(pushBytes)} to technique '{technique}', but it declares no " +
				"KALDRA_PUSH_CONSTANT block and every constant buffer it reflects is already filled by the pass's " +
				".Reads. Declare a push block, or a spare ConstantBuffer for the push to land in.",
				technique);
		}

		if (pushBytes > scalarPushBytes)
		{
			throw new TechniqueMismatchException(
				$"Pass '{PassName}': pushed {Floats(pushBytes)} to technique '{technique}', but its scalar push block " +
				$"holds {scalarPushBytes} bytes. Move the block to a ConstantBuffer the pass .Reads, or shrink the push.",
				technique);
		}
	}

	// Both units, because the caller wrote a ReadOnlySpan<float> and the bound is a byte size.
	private static string Floats(int bytes) => $"{bytes / sizeof(float)} floats ({bytes} bytes)";

	// Every handle must carry a matching access edge on the recording pass. Compared by resource id, not by handle
	// identity: the resource-viewer rewrite (EngineBase.SetGraph) mints fresh passes that preserve ids and only ever
	// widen the sampled set, so it cannot make this fail spuriously.
	private void RequireDeclared(string technique, ReadOnlySpan<ResourceHandle> handles, AccessKind kind, string verb)
	{
		if (!Enabled || _pass is null || handles.IsEmpty)
			return;
		for (var i = 0; i < handles.Length; i++)
			RequireDeclared(technique, handles[i], kind, verb);
	}

	// `sameName` also requires the declared resource's name to match. A draw list's TextureRef sits in a producer's
	// array and can outlive the graph whose handle it holds; ids are only unique within one graph, so after a swap the
	// stale id can name an unrelated resource the new pass happens to declare. Names are unique within a graph too, and
	// a rebuilt graph that keeps the resource keeps both, so the pair tells "the same resource" from "a coincidence".
	// `always` runs the check with validation off, for a binding whose mistake nothing else would report.
	private void RequireDeclared(string technique, ResourceHandle handle, AccessKind kind, string verb, bool sameName = false, bool always = false)
	{
		if ((!Enabled && !always) || _pass is null)
			return;

		var accesses = _pass.Accesses;
		for (var j = 0; j < accesses.Length; j++)
		{
			var declared = accesses[j].Resource;
			if (accesses[j].Kind == kind && declared.Id == handle.Id && (!sameName || string.Equals(declared.Name, handle.Name, StringComparison.Ordinal)))
				return;
		}

		throw new PassBindingException(
			_pass.Name,
			handle.Name,
			$"technique '{technique}' binds '{handle.Name}', but the pass never declared it — add " +
			$"{verb}({handle.Name}) to the pass. Ordering, barriers and image layouts are all derived from the " +
			"declared edges, so an undeclared binding is read in whatever layout the last pass left it in." +
			(sameName ? " A handle kept from an earlier graph names that graph's resource: refresh it when the graph is rebuilt." : ""));
	}
}
