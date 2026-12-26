using System.Collections.Immutable;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Owns what is behind each <see cref="Material"/> handle: its ordered texture ids, its per-material parameter bytes,
/// and — when it was created for a named technique — that pairing. A material is a bundle of neutral handles plus a
/// byte block, so this is pure bookkeeping and is shared rather than reimplemented per backend; the GPU resources stay
/// backend-side and the draw path resolves ids with zero per-draw allocation.
/// <para>
/// The parameter block lives here as a plain CPU array. Backends stage it into their existing per-frame uniform ring
/// during recording, so a material needs no GPU object of its own, no lifetime tracking, and no frames-in-flight
/// hazard — and <see cref="WriteParameters"/> is just a memory copy.
/// </para>
/// </summary>
public sealed class MaterialStore
{
	private sealed class Entry
	{
		public required int[] Textures { get; init; }

		// The handles those ids came from, for what shape each is
		public required Texture[] Handles { get; init; }
		public required byte[] Parameters { get; set; }
		public string? Technique { get; init; }

		// Techniques this material has already been validated against, so the draw path pays the check once per pair
		// rather than per draw. The entry for a technique is dropped when that technique is redefined (hot reload).
		public HashSet<string> Validated { get; } = [];
	}

	private readonly List<Entry> _materials = [];
	private readonly Dictionary<string, Contract> _contracts = [];

	// What a technique expects of a material: how much, and what shape each texture has to be
	private readonly record struct Contract(MaterialLayout Layout, ImmutableArray<ShaderBinding> Samplers)
	{
		public bool IsSameAs(in Contract other) =>
			Layout == other.Layout && Samplers.AsSpan().SequenceEqual(other.Samplers.AsSpan());
	}

	// The first material to bundle each texture id, so a release of a texture a material holds can name the material.
	// Materials live as long as the engine, so an entry is never removed.
	private readonly Dictionary<int, int> _holders = [];

	/// <summary>Record a material's ordered texture ids (slot 0 → the shader's binding 0, …) and return its handle.</summary>
	public Material Create(ReadOnlySpan<Texture> textures) => Create(technique: null, textures, default);

	/// <summary>
	/// Record a material, optionally bound to <paramref name="technique"/> and carrying <paramref name="parameters"/>.
	/// When a technique is named, the pairing is validated at whichever of create-material and define-technique happens
	/// second, so the order the app does them in doesn't decide whether a mismatch is caught.
	/// </summary>
	public Material Create(string? technique, ReadOnlySpan<Texture> textures, ReadOnlySpan<byte> parameters)
	{
		var ids = new int[textures.Length];
		for (var i = 0; i < textures.Length; i++)
			ids[i] = textures[i].Id;

		var entry = new Entry { Textures = ids, Handles = textures.ToArray(), Parameters = parameters.ToArray(), Technique = technique };
		var id = _materials.Count;
		_materials.Add(entry);
		foreach (var texture in ids)
			_holders.TryAdd(texture, id);
		var material = new Material(id);

		if (technique is not null && _contracts.TryGetValue(technique, out var contract))
			Validate(material, technique, contract, entry);
		return material;
	}

	/// <summary>The ordered texture ids a material binds, for the draw path to resolve to bound texture views.</summary>
	public ReadOnlySpan<int> TexturesOf(int materialId) => _materials[materialId].Textures;

	/// <summary>
	/// Refuse to let <paramref name="texture"/> go while a material holds it. A material's textures are fixed when it is
	/// created and the material lives as long as the engine, so a texture bundled into one must too: releasing it would
	/// leave the material binding a destroyed image, behind the binding caches every backend keeps for materials.
	/// </summary>
	public void ThrowIfHeld(Texture texture)
	{
		if (!_holders.TryGetValue(texture.Id, out var material))
			return;
		throw new InvalidOperationException(
			$"Texture {texture.Id} cannot be released: material {material} holds it. A material keeps its textures for as " +
			"long as it lives, which is the engine's lifetime, so a texture bundled into a material lives as long as the " +
			"engine. Release only textures that no material was built from.");
	}

	/// <summary>A material's per-material parameter bytes, for a backend to stage into its per-frame uniform ring. Empty when it carries none.</summary>
	public ReadOnlySpan<byte> ParametersOf(int materialId) => _materials[materialId].Parameters;

	/// <summary>
	/// Overwrite a material's parameter bytes in place. The length must match what it was created with — a material's
	/// block size is the shader contract it was validated against, so a different size is a different material.
	/// </summary>
	public void WriteParameters(int materialId, ReadOnlySpan<byte> parameters)
	{
		var entry = _materials[materialId];
		if (parameters.Length != entry.Parameters.Length)
		{
			throw new InvalidOperationException(
				$"Material {materialId} carries a {entry.Parameters.Length}-byte parameter block but {parameters.Length} bytes were written. " +
				(entry.Parameters.Length == 0
					? "This material was created without parameters; build it with CreateMaterial<T>(technique, in parameters, textures) to give it a block."
					: "Write the same struct the material was created with."));
		}
		parameters.CopyTo(entry.Parameters);
	}

	/// <summary>
	/// Record what a technique expects of a material, derived from its shader reflection — called by the engine on
	/// every <c>DefineTechnique</c>, including the replays a hot reload performs. Re-registering a name with a
	/// different layout revalidates every material built for it, so a shader edit that changes the contract is
	/// reported at the reload instead of shading from a stale binding.
	/// </summary>
	/// <param name="technique">The technique's name.</param>
	/// <param name="layout">How many textures and how many bytes of parameters it reads.</param>
	/// <param name="samplers">The samplers its shader declares, in slot order (<see cref="TechniqueShape.Samplers"/>).</param>
	public void RegisterTechnique(string technique, MaterialLayout layout, ImmutableArray<ShaderBinding> samplers = default)
	{
		var contract = new Contract(layout, samplers.IsDefault ? [] : samplers);
		var changed = !_contracts.TryGetValue(technique, out var previous) || !previous.IsSameAs(contract);
		_contracts[technique] = contract;
		if (!changed)
			return;

		// Forgotten by every material before any is checked, since the first that no longer fits throws: the rest are then
		// held to the new contract at their next draw instead of drawing on by the old one.
		foreach (var entry in _materials)
			entry.Validated.Remove(technique);
		for (var id = 0; id < _materials.Count; id++)
		{
			if (_materials[id].Technique == technique)
				Validate(new Material(id), technique, contract, _materials[id]);
		}
	}

	/// <summary>What a technique expects a material to supply, or null when the technique is not registered.</summary>
	public MaterialLayout? LayoutOf(string technique) => _contracts.TryGetValue(technique, out var contract) ? contract.Layout : null;

	/// <summary>
	/// Check that <paramref name="material"/> can drive <paramref name="technique"/>, memoized per pair so a repeated
	/// draw pays nothing. This is the one place the check lives, so all three backends reject the same mismatch with
	/// the same message rather than each raising its own backend exception — or, in one case, silently clamping to
	/// however many textures the material happened to carry.
	/// </summary>
	public void ValidateAgainst(Material material, string technique)
	{
		var entry = _materials[material.Id];
		if (entry.Validated.Contains(technique))
			return;
		if (_contracts.TryGetValue(technique, out var contract))
			Validate(material, technique, contract, entry);
		else
			entry.Validated.Add(technique); // this technique registered no layout, so there is no contract to check against
	}

	private static void Validate(Material material, string technique, in Contract contract, Entry entry)
	{
		var layout = contract.Layout;
		if (layout.Accepts(entry.Textures.Length, entry.Parameters.Length))
		{
			ValidateShapes(material, technique, contract.Samplers, entry.Handles);
			entry.Validated.Add(technique);
			return;
		}

		if (layout.ComparedTextureCount > 0)
		{
			throw new TechniqueMismatchException(
				$"Material {material.Id} cannot drive technique '{technique}': its shader reads {layout.ComparedTextureCount} " +
				"texture(s) by comparison, and a material's textures are colour formats, which no backend can compare. Give the " +
				"depth texture to the pass with .Samples and draw it as a sampled input, without a material.", technique);
		}

		var problem = entry.Textures.Length < layout.TextureCount
			? $"supplies {entry.Textures.Length} texture(s) but the technique samples {layout.TextureCount}"
			: $"carries a {entry.Parameters.Length}-byte parameter block but the technique reads {layout.ParameterByteSize} bytes";
		var hint = layout.HasParameters && entry.Parameters.Length == 0
			? $" The shader declares a '{ShaderReflection.MaterialParameterName}' block, so build the material with CreateMaterial<T>(\"{technique}\", in parameters, textures)."
			: " A technique's expectations come from its shader's reflection, so this is a disagreement between the shader and the material built for it.";
		throw new TechniqueMismatchException($"Material {material.Id} cannot drive technique '{technique}': it {problem}.{hint}", technique);
	}

	// Each texture must have the shape its slot's sampler was declared for. One that doesn't is undefined to sample, and in
	// practice draws black, with nothing said unless the API's own validation is on.
	private static void ValidateShapes(Material material, string technique, ImmutableArray<ShaderBinding> samplers, Texture[] textures)
	{
		for (var i = 0; i < samplers.Length && i < textures.Length; i++)
		{
			if (samplers[i].Shape is not { } shape || shape == textures[i].Shape)
				continue;
			throw new TechniqueMismatchException(
				$"Material {material.Id} cannot drive technique '{technique}': its shader declares '{samplers[i].Name}' as " +
				$"Sampler{samplers[i].Dimension}, and texture {textures[i].Id}, the material's texture {i}, is {SampledShapes.Describe(textures[i])}. " +
				$"{SampledShapes.Remedy(textures[i].Shape)}", technique);
		}
	}
}
