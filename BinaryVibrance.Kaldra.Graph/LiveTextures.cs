using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Which of the textures an app uploaded it has not released. Each backend's store refuses a dead id by itself, but knows
/// only the id; this lets <see cref="RecordValidator"/> refuse one where the pass, the technique and the sampler are known.
/// </summary>
public sealed class LiveTextures
{
	// Live ids rather than released ones: ids are never reused, so an app that replaces a texture every frame would grow a
	// record of the dead for as long as it runs
	private readonly HashSet<int> _ids = [];

	/// <summary>Record a texture just uploaded.</summary>
	public void Add(Texture texture) => _ids.Add(texture.Id);

	/// <summary>Record that a texture was released.</summary>
	public void Remove(Texture texture) => _ids.Remove(texture.Id);

	/// <summary>
	/// Whether <paramref name="texture"/> can be sampled. One that <see cref="IRenderContext.ResolveInspectable"/> handed out
	/// can: it names a graph resource, and was made for the frame that uses it.
	/// </summary>
	public bool Contains(Texture texture) => texture.Id >= InspectableResource.DebugTextureBase || _ids.Contains(texture.Id);
}
