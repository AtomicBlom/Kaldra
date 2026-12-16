using BinaryVibrance.Kaldra.Core.Animation;

namespace BinaryVibrance.Kaldra.Assets;

/// <summary>A model flattened to drawable primitives — what an app turns into engine meshes/materials.</summary>
public sealed class LoadedModel
{
	/// <summary>The model's primitives, each ready to become a <c>Mesh</c> + <c>Material</c>.</summary>
	public required IReadOnlyList<ModelPrimitive> Primitives { get; init; }

	/// <summary>
	/// The model's skeleton, or null if it is not rigged. Shared by every skinned primitive; the
	/// <see cref="ModelPrimitive.SkinnedVertices"/> bone indices reference its joint array. Kaldra reads the first
	/// glTF skin (a single-character model has exactly one).
	/// </summary>
	public Skeleton? Skeleton { get; init; }

	/// <summary>The model's animation clips, in glTF order; empty when unrigged or unanimated.</summary>
	public IReadOnlyList<AnimationClip> Clips { get; init; } = [];

	/// <summary>
	/// The places the model names: its nodes that hold no mesh and aren't joints, in glTF order. A modelling tool's empties
	/// come through as these.
	/// </summary>
	public IReadOnlyList<ModelMarker> Markers { get; init; } = [];
}
