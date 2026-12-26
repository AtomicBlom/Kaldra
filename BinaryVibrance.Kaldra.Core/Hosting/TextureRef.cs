using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>
/// A texture to sample, from either of the two places one comes from: an engine <see cref="Texture"/> the app uploaded, or a
/// graph texture (an <see cref="ITextureHandle"/>) that an earlier pass rendered. It is what a draw, a full-screen draw and a
/// dispatch sample (<see cref="SampledTextures"/>), and what one slot of an <see cref="IRenderContext.DrawList{TVertex}"/>
/// does — a minimap, a portal view, a blurred backdrop shown inside a UI. A handle of either kind converts to one, so the
/// name is seldom written.
/// <para>
/// A graph texture is read like any other sampled input: the pass must declare it with <c>.Samples</c>, which is what orders
/// it after its producer and puts it in a sampleable layout. Recording with an undeclared one throws
/// <see cref="PassBindingException"/>. The backend resolves it to the resource's live image when the pass records, so the
/// reference stays valid across resizes and graph swaps that keep the handle. An uploaded texture is declared nowhere, since
/// nothing in the frame writes it.
/// </para>
/// <para>
/// A value type holding at most one reference, so a producer keeps an array of these and rewrites it in place without
/// allocating. <c>default</c> names nothing and is refused where a texture is required.
/// </para>
/// </summary>
public readonly struct TextureRef : IEquatable<TextureRef>
{
	private readonly Texture _texture;

	/// <summary>Sample an engine texture.</summary>
	public TextureRef(Texture texture) => _texture = texture;

	/// <summary>
	/// Sample a graph texture. <paramref name="handle"/> must come from the graph the engine is running; the pass that
	/// samples it declares it with <c>.Samples</c>.
	/// </summary>
	/// <exception cref="ArgumentException">The handle is not a graph resource (a foreign <see cref="ITextureHandle"/> implementation).</exception>
	public TextureRef(ITextureHandle handle)
	{
		ArgumentNullException.ThrowIfNull(handle);
		Resource = handle as ResourceHandle
			?? throw new ArgumentException($"'{handle.GetType().Name}' is not a graph resource; a TextureRef samples a handle the graph declared.", nameof(handle));
	}

	/// <summary>The graph resource this samples, or null when it samples an engine <see cref="Texture"/>.</summary>
	public ResourceHandle? Resource { get; }

	/// <summary>Whether this samples a graph texture rather than an engine one.</summary>
	public bool IsGraph => Resource is not null;

	/// <summary>Whether this names nothing: neither a graph resource nor a minted engine texture.</summary>
	public bool IsEmpty => Resource is null && _texture.Id == 0;

	/// <summary>The engine texture this samples.</summary>
	/// <exception cref="InvalidOperationException">This samples a graph texture.</exception>
	public Texture Texture => Resource is null
		? _texture
		: throw new InvalidOperationException($"This TextureRef samples graph texture '{Resource.Name}', not an engine Texture.");

	/// <summary>
	/// The one number a backend binds this by: an uploaded texture's own <see cref="Texture.Id"/>, or a graph resource's id
	/// offset by <see cref="InspectableResource.DebugTextureBase"/>. It is the encoding
	/// <see cref="IRenderContext.ResolveInspectable"/> already hands out, so a backend resolves every live graph image through
	/// one branch, and two bindings are compared as one integer whichever kind each is. Texture stores never mint an id that
	/// reaches the base, so the two ranges cannot overlap.
	/// </summary>
	public int BindingId => Resource is { } resource ? InspectableResource.DebugTextureBase + resource.Id : _texture.Id;

	/// <summary>Sample an engine texture.</summary>
	public static implicit operator TextureRef(Texture texture) => new(texture);

	/// <summary>
	/// Sample a graph texture: a colour or depth target, or a depth cube. An unassigned handle names nothing, as
	/// <c>default</c> does.
	/// </summary>
	/// <exception cref="ArgumentException">The handle is a buffer.</exception>
	public static implicit operator TextureRef(ResourceHandle? handle) => handle switch
	{
		null => default,
		ITextureHandle texture => new(texture),
		_ => throw new ArgumentException($"'{handle.Name}' is a buffer, which no sampler reads. A pass's buffers reach its technique through .Reads and .ReadWrites.", nameof(handle)),
	};

	/// <inheritdoc/>
	public bool Equals(TextureRef other) => ReferenceEquals(Resource, other.Resource) && _texture == other._texture;

	/// <inheritdoc/>
	public override bool Equals(object? obj) => obj is TextureRef other && Equals(other);

	/// <inheritdoc/>
	public override int GetHashCode() => Resource is null ? _texture.GetHashCode() : Resource.Id;

	/// <summary>Whether both name the same texture.</summary>
	public static bool operator ==(TextureRef left, TextureRef right) => left.Equals(right);

	/// <summary>Whether they name different textures.</summary>
	public static bool operator !=(TextureRef left, TextureRef right) => !left.Equals(right);

	/// <inheritdoc/>
	public override string ToString() => Resource is null ? _texture.ToString() : $"Graph({Resource.Name})";
}
