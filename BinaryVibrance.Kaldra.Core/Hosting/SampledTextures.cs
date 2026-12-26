using System.Runtime.CompilerServices;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>
/// The textures one draw or dispatch samples, in the order its shader declares the samplers: the first fills the first
/// sampler, the second the second. Each is a target the graph rendered, which the pass declares with <c>.Samples</c>, or a
/// <see cref="Texture"/> the app uploaded, which needs no declaration; the two mix in any order.
/// <code>
/// ctx.FullScreen("grade", frame, table);
/// ctx.Draw(new DrawCall { Mesh = mesh, Technique = "forward", Sampled = [albedo, normals, shadowMap] });
/// </code>
/// There is one for every sampler, of the shape the sampler was declared for: a draw with too few, too many, one that is
/// unassigned or released, or one of another shape throws rather than sampling something else.
/// </summary>
/// <remarks>
/// A view of the caller's memory, like the span it is made from, so nothing is copied or allocated. It is made from handles
/// listed in the call, or from a span or array of <see cref="TextureRef"/> or of graph handles that the caller keeps.
/// </remarks>
[CollectionBuilder(typeof(SampledTextures), nameof(Create))]
public readonly ref struct SampledTextures
{
	// One of the two is empty
	private readonly ReadOnlySpan<TextureRef> _textures;
	private readonly ReadOnlySpan<ResourceHandle> _targets;

	private SampledTextures(ReadOnlySpan<TextureRef> textures) => _textures = textures;

	private SampledTextures(ReadOnlySpan<ResourceHandle> targets) => _targets = targets;

	/// <summary>How many textures there are.</summary>
	public int Length => _textures.Length + _targets.Length;

	/// <summary>Whether there are none.</summary>
	public bool IsEmpty => Length == 0;

	/// <summary>The texture for the shader's sampler number <paramref name="index"/>.</summary>
	/// <exception cref="ArgumentException">The handle there is a buffer, which no sampler reads.</exception>
	public TextureRef this[int index] => _targets.IsEmpty ? _textures[index] : _targets[index];

	/// <summary>The textures in <paramref name="textures"/>, in order: what a collection expression makes.</summary>
	public static SampledTextures Create(ReadOnlySpan<TextureRef> textures) => new(textures);

	/// <summary>Sample a list of graph targets and uploaded textures.</summary>
	public static implicit operator SampledTextures(ReadOnlySpan<TextureRef> textures) => new(textures);

	/// <summary>Sample a list of graph targets and uploaded textures.</summary>
	public static implicit operator SampledTextures(TextureRef[]? textures) => new(textures.AsSpan());

	/// <summary>Sample a list of graph targets.</summary>
	public static implicit operator SampledTextures(ReadOnlySpan<ResourceHandle> targets) => new(targets);

	/// <summary>Sample a list of graph targets.</summary>
	public static implicit operator SampledTextures(ResourceHandle[]? targets) => new((ReadOnlySpan<ResourceHandle>)targets);

	/// <summary>Walks the textures in order.</summary>
	public Enumerator GetEnumerator() => new(this);

	/// <summary>Walks a <see cref="SampledTextures"/> in order.</summary>
	public ref struct Enumerator
	{
		private readonly SampledTextures _textures;
		private int _index = -1;

		internal Enumerator(SampledTextures textures) => _textures = textures;

		/// <summary>The texture the walk is at.</summary>
		public readonly TextureRef Current => _textures[_index];

		/// <summary>Go to the next texture; false when there is none.</summary>
		public bool MoveNext() => ++_index < _textures.Length;
	}
}
