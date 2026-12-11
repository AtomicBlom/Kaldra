namespace BinaryVibrance.Kaldra.Core.Graph;

/// <summary>
/// One edge in the graph: a pass touches a resource in a particular way. The complete set of these
/// across all passes is the only thing the Execute layer needs to derive ordering and barriers.
/// </summary>
/// <param name="Resource">The resource touched.</param>
/// <param name="Kind">How it is touched.</param>
/// <param name="Layer">
/// The array layer a depth attachment renders into or tests against — a cube target's face
/// (<see cref="DepthCubeFace"/>), 0 for every other resource. A sample reads every layer, whatever this says.
/// </param>
public readonly record struct ResourceAccess(ResourceHandle Resource, AccessKind Kind, int Layer = 0);
