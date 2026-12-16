using BinaryVibrance.Kaldra.Core.Graph;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// Which physical image each handle of a graph names this frame. A history (<see cref="HistoryPair"/>) has two images,
/// and its two handles trade them after every frame, so what was written through <see cref="HistoryPair.Current"/> is read
/// through <see cref="HistoryPair.Previous"/> a frame later without anything being copied. Every other handle names its
/// own image always.
/// <para>
/// A backend allocates each handle of a history an image as it does any <see cref="ResourceKind.Persistent"/>'s, filed
/// under that handle's id, and looks one up for a frame through <see cref="Image"/>. State a backend tracks across frames
/// (a layout, the last access) belongs to the image, so it is filed under the same id. Either image is used as both
/// handles are, so each is created with every usage either handle has (<see cref="UsedAs"/>).
/// </para>
/// </summary>
public sealed class HistorySwap
{
	// By handle id: the other handle of its history, or its own id for a handle that is in none
	private readonly int[] _other;
	private bool _swapped;

	public HistorySwap(IReadOnlyList<ResourceHandle> resources)
	{
		_other = new int[resources.Count];
		for (var id = 0; id < _other.Length; id++)
			_other[id] = id;
		foreach (var resource in resources)
			if (resource is ColorHandle { LastFrameOf: { } current })
				(_other[resource.Id], _other[current.Id]) = (current.Id, resource.Id);
	}

	/// <summary>The id the image that handle <paramref name="id"/> names this frame is filed under.</summary>
	public int Image(int id) => _swapped ? _other[id] : id;

	/// <summary>Whether the image filed under <paramref name="id"/> needs a usage, given the handles that have it: its own
	/// handle does, or the other handle of its history, which names this image every second frame.</summary>
	public bool UsedAs(IReadOnlySet<int> handlesWithUsage, int id) => handlesWithUsage.Contains(id) || handlesWithUsage.Contains(_other[id]);

	/// <summary>The id of the other handle of <paramref name="id"/>'s history, or <paramref name="id"/> itself for a handle in none.</summary>
	public int Other(int id) => _other[id];

	/// <summary>Trade every history's images: this frame's becomes last frame's.</summary>
	public void EndFrame() => _swapped = !_swapped;

	/// <summary>
	/// The debug name of the image filed under <paramref name="resource"/>'s id. A history's handles name either of its
	/// images from frame to frame, so its images are told apart by number instead of by a handle's name.
	/// </summary>
	public string ImageName(ResourceHandle resource) => resource switch
	{
		ColorHandle { LastFrameOf: { } current } => $"{current.Name}#history1",
		_ when _other[resource.Id] != resource.Id => $"{resource.Name}#history0",
		_ => $"{resource.Name}#persistent",
	};
}
