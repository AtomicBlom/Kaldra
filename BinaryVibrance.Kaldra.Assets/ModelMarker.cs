using System.Numerics;

namespace BinaryVibrance.Kaldra.Assets;

/// <summary>
/// A place named in a model: a node with nothing to draw, such as where something is to be attached. What the name means
/// is the app's business.
/// </summary>
/// <param name="Name">The node's name.</param>
/// <param name="Transform">From the node's own space to the model's: the space <see cref="ModelPrimitive.Vertices"/> are in.</param>
public readonly record struct ModelMarker(string Name, Matrix4x4 Transform);
